using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace CXRAIHelper
{
    internal enum TeaPose { Ready, LookLeft, LookRight, Blink, WaveIn, Wave, Thumb, Lift, Camera, Cup, Notes, Laptop, Land, Gaze }

    internal struct TeaBeat
    {
        public readonly TeaPose Pose;
        public readonly int Detail, Milliseconds;
        public readonly bool Between;

        public TeaBeat(TeaPose pose, int detail, int milliseconds, bool between = false)
        {
            Pose = pose;
            Detail = detail;
            Milliseconds = milliseconds;
            Between = between;
        }
    }

    internal static class TeaMotion
    {
        internal const int IdleCycleMs = 15000, FollowMs = 12000;

        internal static bool FollowsPointer(long idleMs) => idleMs % IdleCycleMs < FollowMs;

        internal static Point Aim(Point cursor, Point eyes, int size)
        {
            double dx = cursor.X - eyes.X, dy = cursor.Y - eyes.Y;
            double distance = Math.Max(size * .5, Math.Sqrt(dx * dx + dy * dy));
            return new Point((int)Math.Round(2 * dx / distance), (int)Math.Round(2 * dy / distance));
        }

        internal static Point Turn(Point current, Point target) => new Point(
            current.X + Math.Sign(target.X - current.X), current.Y + Math.Sign(target.Y - current.Y));

        internal static TeaPose Rest(string state)
        {
            switch (state)
            {
                case "hello": return TeaPose.Wave;
                case "chat": return TeaPose.Notes;
                case "desktop": return TeaPose.Laptop;
                default: return TeaPose.Ready;
            }
        }

        internal static TeaPose Gaze(int horizontalOffset, int size)
        {
            if (Math.Abs(horizontalOffset) <= size / 9) return TeaPose.Ready;
            return horizontalOffset < 0 ? TeaPose.LookLeft : TeaPose.LookRight;
        }

        internal static bool IsDrag(Point start, Point current, int threshold)
        {
            return Math.Abs(current.X - start.X) > threshold || Math.Abs(current.Y - start.Y) > threshold;
        }

        private static TeaBeat[] Pulse(TeaPose pose, int step, int hold)
        {
            return new[] { new TeaBeat(pose, 0, step), new TeaBeat(pose, 1, step), new TeaBeat(pose, 2, step),
                new TeaBeat(pose, 3, step), new TeaBeat(pose, 4, hold), new TeaBeat(pose, 3, step),
                new TeaBeat(pose, 2, step), new TeaBeat(pose, 1, step), new TeaBeat(pose, 0, step) };
        }

        internal static void Swing(ref double angle, ref double speed, double travel, double seconds)
        {
            speed += Math.Max(-6, Math.Min(6, travel)) * 22;
            double step = Math.Max(0, Math.Min(.08, seconds)) / 8;
            for (int index = 0; index < 8; index++)
            {
                speed += (-65 * angle - 7 * speed) * step;
                angle = Math.Max(-22, Math.Min(22, angle + speed * step));
            }
        }

        internal static readonly TeaBeat[] Breathe = Pulse(TeaPose.Ready, 150, 280);
        internal static readonly TeaBeat[] Blink = { new TeaBeat(TeaPose.Blink, 0, 115) };
        private static TeaBeat[] WithTravel(TeaPose pose, TeaBeat[] beats, bool enter = true, bool leave = true)
        {
            var sequence = new List<TeaBeat>(beats.Length + 10);
            if (enter) for (int stage = 0; stage < 5; stage++) sequence.Add(new TeaBeat(pose, stage, 30, true));
            sequence.AddRange(beats);
            if (leave) for (int stage = 4; stage >= 0; stage--) sequence.Add(new TeaBeat(pose, stage, 30, true));
            return sequence.ToArray();
        }

        internal static readonly TeaBeat[] Left = WithTravel(TeaPose.LookLeft, Pulse(TeaPose.LookLeft, 70, 650));
        internal static readonly TeaBeat[] Right = WithTravel(TeaPose.LookRight, Pulse(TeaPose.LookRight, 70, 650));
        internal static readonly TeaBeat[] Photo = WithTravel(TeaPose.Camera, Pulse(TeaPose.Camera, 90, 760));
        internal static readonly TeaBeat[] TeaBreak = WithTravel(TeaPose.Cup, Pulse(TeaPose.Cup, 120, 920));
        internal static readonly TeaBeat[] Praise = WithTravel(TeaPose.Thumb, Pulse(TeaPose.Thumb, 65, 680));
        internal static readonly TeaBeat[] PickUp = WithTravel(TeaPose.Lift, new[] { new TeaBeat(TeaPose.Lift, 3, 30) }, true, false);
        internal static readonly TeaBeat[] Write = Pulse(TeaPose.Notes, 90, 260);
        internal static readonly TeaBeat[] Type = Pulse(TeaPose.Laptop, 65, 140);
        internal static readonly TeaBeat[] Land = BuildLanding();
        private static TeaBeat[] BuildLanding()
        {
            var beats = new List<TeaBeat>(WithTravel(TeaPose.Lift, new TeaBeat[0], false, true));
            for (int depth = 4; depth >= 0; depth--) beats.Add(new TeaBeat(TeaPose.Land, depth, 45));
            return beats.ToArray();
        }
        internal static readonly TeaBeat[] Greet = WithTravel(TeaPose.WaveIn, WithTravel(TeaPose.Wave, new[] { new TeaBeat(TeaPose.Wave, 0, 90),
            new TeaBeat(TeaPose.Wave, 2, 75), new TeaBeat(TeaPose.Wave, 4, 145), new TeaBeat(TeaPose.Wave, 2, 80),
            new TeaBeat(TeaPose.Wave, 0, 110), new TeaBeat(TeaPose.Wave, 2, 80), new TeaBeat(TeaPose.Wave, 4, 180),
            new TeaBeat(TeaPose.Wave, 2, 80), new TeaBeat(TeaPose.Wave, 0, 100) }));

        internal static TeaBeat[] Look(TeaPose direction)
        {
            return direction == TeaPose.LookLeft ? Left : direction == TeaPose.LookRight ? Right : Greet;
        }
    }

    internal sealed class TeaSprites : IDisposable
    {
        private readonly int _size;
        private readonly string _prefix;
        private readonly bool _pixel;
        private readonly Dictionary<string, Bitmap[]> _strips = new Dictionary<string, Bitmap[]>();

        public TeaSprites(int size, string appearance)
        {
            _size = size;
            _pixel = appearance == "pixel";
            switch (appearance)
            {
                case "pixel": _prefix = "CXRAI.Pixel."; break;
                case "summer": _prefix = "CXRAI.Summer."; break;
                case "dragon": _prefix = "CXRAI.Dragon."; break;
                case "dumpling": _prefix = "CXRAI.Dumpling."; break;
                default: _prefix = "CXRAI.Tea."; break;
            }
        }

        public Bitmap Get(TeaPose pose, int detail, bool between = false)
        {
            string key = (between ? "Into" : string.Empty) + pose;
            if (pose == TeaPose.Gaze) { key = "Gaze" + (detail / 5); detail %= 5; }
            if (!_strips.TryGetValue(key, out Bitmap[] frames))
            {
                frames = new Bitmap[5];
                _strips.Add(key, frames);
                try
                {
                    using (Stream stream = typeof(TeaSprites).Assembly.GetManifestResourceStream(_prefix + key + ".png"))
                    using (var source = new Bitmap(stream))
                    {
                        if (source.Width != source.Height * frames.Length) throw new InvalidDataException(pose.ToString());
                        for (int index = 0; index < frames.Length; index++)
                        {
                            frames[index] = new Bitmap(_size, _size, PixelFormat.Format32bppPArgb);
                            using (Graphics graphics = Graphics.FromImage(frames[index]))
                            {
                                graphics.CompositingMode = CompositingMode.SourceCopy;
                                graphics.InterpolationMode = _pixel ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
                                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                                graphics.DrawImage(source, new Rectangle(0, 0, _size, _size),
                                    index * source.Height, 0, source.Height, source.Height, GraphicsUnit.Pixel);
                            }
                        }
                    }
                }
                catch
                {
                    foreach (Bitmap frame in frames) frame?.Dispose();
                    _strips.Remove(key);
                    throw;
                }
            }
            return frames[detail];
        }

        public void Dispose()
        {
            foreach (Bitmap[] strip in _strips.Values)
                foreach (Bitmap frame in strip) frame.Dispose();
            _strips.Clear();
        }
    }
}
