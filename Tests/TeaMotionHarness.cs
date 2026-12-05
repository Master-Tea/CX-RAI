using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class TeaMotionHarness
{
    private static Type pet, motion, pose, sprites;
    private static readonly string[] Styles = {"field", "dumpling", "pixel", "summer", "dragon"};
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static object Field(string name) => pet.GetField(name, Static).GetValue(null);
    private static void Set(string name, object value) => pet.GetField(name, Static).SetValue(null, value);
    private static object Call(string name, params object[] args) => pet.GetMethod(name, Static).Invoke(null, args);
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Finish() { for (int index = 0; Field("_clip") != null && index < 80; index++) Call("AnimTimerTick"); }
    private static IntPtr PointParam(Point point) => new IntPtr((point.X & 65535) | ((point.Y & 65535) << 16));
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr word, IntPtr value);
    [DllImport("advapi32.dll")] private static extern int RegOverridePredefKey(IntPtr key, IntPtr replacement);

    private static Bitmap Frame(object atlas, string name, int stage, bool between = false) =>
        (Bitmap)sprites.GetMethod("Get").Invoke(atlas, new[] { Enum.Parse(pose, name), (object)stage, between });

    private static string Signature(Bitmap frame)
    {
        using (var encoded = new MemoryStream())
        {
            frame.Save(encoded, ImageFormat.Png);
            return Convert.ToBase64String(encoded.ToArray());
        }
    }

    private static void InspectFrames()
    {
        var portraits = new HashSet<string>();
        foreach (int size in new[] {128, 192, 256}) foreach (string style in Styles)
        using (var atlas = (IDisposable)Activator.CreateInstance(sprites, size, style))
        {
            if (size == 128) Check(portraits.Add(Signature(Frame(atlas,"Ready",0))), "Duplicate pet artwork: " + style);
            if (style == "dragon")
            {
                var anchors = new[] {"LookLeft", "Ready", "LookRight"};
                for (int index = 0; index < anchors.Length; index++)
                    Check(Signature(Frame(atlas,anchors[index],0)) == Signature(Frame(atlas,"Gaze",10+index*2)), "Dragon face changed between idle and tracking: " + anchors[index]);
            }
            foreach (var sequence in motion.GetFields(Static).Where(field => field.FieldType.IsArray))
            foreach (object beat in (Array)sequence.GetValue(null))
            {
                var type = beat.GetType();
                var image = Frame(atlas, type.GetField("Pose").GetValue(beat).ToString(), (int)type.GetField("Detail").GetValue(beat), (bool)type.GetField("Between").GetValue(beat));
                Check(image.Width == size && image.Height == size && image.GetPixel(size / 2, size / 2).A > 200 && image.GetPixel(0, 0).A == 0, "Blank/clipped: " + style + " " + sequence.Name);
            }
            for (int cell = 0; cell < 75; cell++)
            {
                var frame = Frame(atlas, "Gaze", cell);
                Check(frame.GetPixel(size / 2, size / 2).A > 200 && frame.GetPixel(0,0).A == 0, "Invalid gaze " + style + " " + cell);
            }
            if (style == "pixel")
            {
                var colors = new HashSet<int>();
                var frame = Frame(atlas, "Gaze", 4);
                for (int row = 0; row < size; row++) for (int col = 0; col < size; col++) colors.Add(frame.GetPixel(col, row).ToArgb());
                Check(colors.Count <= 34 && colors.All(color => (uint)color >> 24 == 255 || color == 0), "Pixel edges were filtered");
            }
        }
    }

    private static void Preview(string output)
    {
        Directory.CreateDirectory(output);
        var durations = new List<string>();
        var atlases = Styles.Select(style => (IDisposable)Activator.CreateInstance(sprites, 192, style)).ToArray();
        Action<string,int,bool,int> capture = (key, stage, between, milliseconds) =>
        {
            using (var image = new Bitmap(atlases.Length * 192, 192))
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.Clear(Color.FromArgb(232, 236, 234));
                for (int index = 0; index < atlases.Length; index++) graphics.DrawImageUnscaled(Frame(atlases[index], key, stage, between), index * 192, 0);
                image.Save(Path.Combine(output, durations.Count.ToString("D3") + ".png"), ImageFormat.Png);
            }
            durations.Add(milliseconds.ToString());
        };
        try
        {
            foreach (int cell in new[] {12,11,10,35,60,36,7,33,29,54,29,33,37,43,24,49,68,37,12}) capture("Gaze", cell, false, 115);
            foreach (string name in new[] {"Greet", "Praise", "PickUp", "Land", "Photo", "TeaBreak", "Write", "Type"})
            foreach (object beat in (Array)motion.GetField(name, Static).GetValue(null))
            {
                var type = beat.GetType();
                capture(type.GetField("Pose").GetValue(beat).ToString(), (int)type.GetField("Detail").GetValue(beat), (bool)type.GetField("Between").GetValue(beat), (int)type.GetField("Milliseconds").GetValue(beat));
            }
        }
        finally { foreach (var atlas in atlases) atlas.Dispose(); }
        File.WriteAllLines(Path.Combine(output, "timing.txt"), durations);
    }

    private static void Exercise(Form form, string scratch, string style)
    {
        const int down = 0x201, up = 0x202, move = 0x200;
        Check(!form.Visible, "Hidden start revived by message pump");
        Set("_systemMotionEnabled", true);
        Set("_hiddenByUser", false);
        string other = style == "field" ? "dumpling" : "field";
        Call("ApplyConfig", true, 192, false, "pet_only", "rounded", true, other);
        Call("ApplyState", "chat");
        var position = form.Location;
        Check(form.Visible && Field("_pose").ToString() == "Notes", "Chat pose");
        Call("ApplyConfig", true, 192, false, "pet_only", "rounded", true, style);
        Check((string)Field("_appearance") == style && form.Location == position && (string)Field("_state") == "chat", "Switch lost position or chat state");
        var saved = File.ReadAllText(Path.Combine(scratch, "pet-state.json"));
        Check(saved.Contains(style) && (string)Call("ReadPetState", "appearance") == style, "Helper did not remember style");
        var origin = new Point(96, 105);
        Check(SendMessage(form.Handle, 0x84, IntPtr.Zero, PointParam(form.PointToScreen(Point.Empty))).ToInt32() == -1, "Corner intercepted input");
        Check(SendMessage(form.Handle, 0x84, IntPtr.Zero, PointParam(form.PointToScreen(origin))).ToInt32() == 1, "Body not clickable");
        SendMessage(form.Handle, down, (IntPtr)1, PointParam(origin));
        SendMessage(form.Handle, up, IntPtr.Zero, PointParam(origin));
        Check((string)Field("_state") == "chat" && (Field("_clip") == motion.GetField("Praise", Static).GetValue(null) || Field("_clip") == motion.GetField("Greet", Static).GetValue(null)), "Tap lost active work or did not react");
        Finish();
        Check(Field("_pose").ToString() == "Notes", "Failed to return to work");
        Call("ApplyState", "idle");
        SendMessage(form.Handle, down, (IntPtr)1, PointParam(origin));
        SendMessage(form.Handle, move, (IntPtr)1, PointParam(new Point(98, 106)));
        Check(form.Location == position && !(bool)Field("_dragging"), "Pointer jitter moved window");
        SendMessage(form.Handle, move, (IntPtr)1, PointParam(new Point(111, 110)));
        Check((bool)Field("_dragging") && form.Location != position && Field("_clip") == motion.GetField("PickUp", Static).GetValue(null), "Drag did not pick up");
        var swing = motion.GetMethod("Swing", Static);
        object[] sample = {0d, 0d, 2d, .024}; swing.Invoke(null, sample);
        Check((double)sample[0] > 0 && (double)sample[0] <= 22, "Body must lag the moving grip");
        sample[2] = 0d; for (int index = 0; index < 140; index++) swing.Invoke(null, sample);
        Check(Math.Abs((double)sample[0]) < .01, "Swing must settle under a stationary pointer");
        SendMessage(form.Handle, move, (IntPtr)1, PointParam(new Point(81, 100)));
        SendMessage(form.Handle, up, IntPtr.Zero, PointParam(origin));
        Check(Field("_clip") == motion.GetField("Land", Static).GetValue(null), "Round-trip drag fired a click");
        Finish();
        Check(!Directory.Exists(Path.Combine(scratch, "PetClick")), "Play-only interaction emitted a launch request");
        Check(motion.GetMethod("Gaze", Static).Invoke(null, new object[] {-70,192}).ToString() == "LookLeft" &&
              motion.GetMethod("Gaze", Static).Invoke(null, new object[] {70,192}).ToString() == "LookRight", "Gaze direction");
        Set("_hoverArmed", true); Set("_nextHover", 0L); Call("ReactToHover");
        var firstHover = Field("_clip"); Check(firstHover != null && !(bool)Field("_hoverArmed"), "No hover response");
        Call("ReactToHover"); Check(Field("_clip") == firstHover, "Hover restarted itself");
        Call("ApplyConfig", true, 256, false, "pet_only", "rounded", false, style);
        Check(!((System.Windows.Forms.Timer)Field("_animTimer")).Enabled && !((System.Windows.Forms.Timer)Field("_idleTimer")).Enabled && !((Stopwatch)Field("IdleClock")).IsRunning, "Disabled animation still ticking");
        Call("ApplyState", "desktop"); Check(Field("_pose").ToString() == "Laptop", "Static desktop pose");
        Call("ApplyState", "hide");
        Call("ApplyConfig", true, 128, false, "pet_only", "rounded", true, other);
        Check(!form.Visible && Field("_clip") == null, "Style switch revived a hidden pet");
    }

    private static void TimeAttention(Form form)
    {
        var aim = motion.GetMethod("Aim", Static);
        foreach (var target in new[] {new Point(-500,0),new Point(500,0),new Point(0,-500),new Point(0,500),new Point(700,700),Point.Empty})
        {
            var result = (Point)aim.Invoke(null,new object[] {target,Point.Empty,192});
            Check(Math.Sign(result.X)==Math.Sign(target.X) && Math.Sign(result.Y)==Math.Sign(target.Y), "Cursor directional aim " + target);
        }
        form.Invoke(new Action(() => {
            ((Stopwatch)Field("IdleClock")).Reset();
            Set("_lastBreak", -1L);
            Call("ApplyConfig",true,192,false,"pet_only","rounded",true,"pixel");
            Call("ApplyState","idle");
        }));
        var timer=Stopwatch.StartNew();
        long previous=0, gazing=0;
        bool facing=true;
        var frames=new HashSet<int>();
        while (timer.ElapsedMilliseconds < 15000)
        {
            int detail=(int)form.Invoke(new Func<int>(() => Field("_pose").ToString()=="Gaze"?(int)Field("_detail"):-1));
            long now=timer.ElapsedMilliseconds;
            if (facing) gazing+=now-previous;
            facing=detail>=0;
            if (facing) frames.Add(detail);
            previous=now;
            Thread.Sleep(23);
        }
        double ratio=(double)gazing/previous;
        Check(ratio>.77 && ratio<.84 && frames.Count>=3,"Wall-time gaze ratio or breathing failed: " + ratio);
        Console.WriteLine("TIMING: gaze {0:F1}% of {1} ms visible idle, {2} different gaze frames",ratio*100,previous,frames.Count);
        form.Invoke(new Action(() => Call("ApplyState","hide")));
    }

    private static void TimeGesture(Form form, string style)
    {
        form.Invoke(new Action(() =>
        {
            Call("ApplyConfig", true, 192, false, "pet_only", "rounded", true, style);
            Call("ApplyState", "idle"); Call("PlayClip", motion.GetField("Greet", Static).GetValue(null));
        }));
        var watch = Stopwatch.StartNew();
        var seen = new HashSet<int>();
        while (watch.ElapsedMilliseconds < 6500)
        {
            int index = (int)form.Invoke(new Func<int>(() => Field("_clip") == null ? -1 : (int)Field("_beatIndex")));
            if (index < 0) break;
            seen.Add(index);
            Thread.Sleep(12);
        }
        Check(watch.ElapsedMilliseconds < 6500 && seen.Count >= 18, "Real message pump did not play distinct in-betweens for " + style);
        Console.WriteLine("TIMING {0}: observed {1} gesture beats in {2} ms", style, seen.Count, watch.ElapsedMilliseconds);
        form.Invoke(new Action(() => Call("ApplyState", "hide")));
    }

    [STAThread] public static int Main(string[] args)
    {
        string temporaryKey = @"Software\CXRAITeaProbe-" + Guid.NewGuid().ToString("N");
        var currentUser = new IntPtr(unchecked((int)0x80000001));
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(temporaryKey))
            {
                Check(RegOverridePredefKey(currentUser, key.Handle.DangerousGetHandle()) == 0, "Could not isolate registry");
                try
                {
                    var helper = Assembly.LoadFrom(args[0]);
                    var engine = helper.GetType("CXRAIHelper.CommandEngine");
                    engine.GetProperty("BridgeDirectory").SetValue(null, args[1]);
                    foreach (string style in Styles)
                    {
                        var request = engine.GetMethod("ParseRequest").Invoke(null, new object[] {"{\"action\":\"pet:config\",\"appearance\":\""+style+"\"}"});
                        Check((string)request.GetType().GetField("Appearance").GetValue(request) == style, "Bridge dropped appearance");
                    }
                    pet = helper.GetType("CXRAIHelper.DesktopPet"); motion = helper.GetType("CXRAIHelper.TeaMotion");
                    pose = helper.GetType("CXRAIHelper.TeaPose"); sprites = helper.GetType("CXRAIHelper.TeaSprites");
                    InspectFrames();
                    if (args.Length == 3) Preview(args[2]);
                    Set("_pendingState", "hide"); Call("Start");
                    Form form = null;
                    for (int attempt = 0; attempt < 200; attempt++)
                    {
                        form = Field("_form") as Form;
                        if (form != null && form.IsHandleCreated && Field("_animTimer") != null) break;
                        Thread.Sleep(15);
                    }
                    Check(form != null && form.IsHandleCreated, "Pet window did not initialize");
                    foreach (string style in Styles) { form.Invoke(new Action(() => Exercise(form, args[1], style))); TimeGesture(form, style); }
                    TimeAttention(form);
                }
                finally { RegOverridePredefKey(currentUser, IntPtr.Zero); }
            }
            Console.WriteLine("PASS: {0} distinct embedded styles at 128/192/256, native hit tests, tap/hover/drag, state restoration, reduced motion, hidden cold start, persisted appearance, pixel palette and wall-time gaze", Styles.Length);
            return 0;
        }
        catch (Exception failure) { Console.Error.WriteLine(failure); return 1; }
        finally { Registry.CurrentUser.DeleteSubKeyTree(temporaryKey, false); }
    }
}
