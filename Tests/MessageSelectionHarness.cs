using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;
using Windows.System;
namespace Windows.Foundation {
 public struct Point {public double X,Y;public Point(double x,double y){X=x;Y=y;}}
 public struct Rect {public double X,Y,Width,Height;public Rect(double x,double y,double w,double h){X=x;Y=y;Width=w;Height=h;}public double Left=>X;public double Right=>X+Width;public double Top=>Y;public double Bottom=>Y+Height;public bool Contains(Point p)=>p.X>=Left&&p.X<=Right&&p.Y>=Top&&p.Y<=Bottom;}
}
namespace Windows.Foundation.Metadata {public static class ApiInformation {public static bool Highlights=true;public static bool IsPropertyPresent(string type,string name)=>Highlights;}}
namespace Windows.UI {public struct Color {public static Color FromArgb(byte a,byte r,byte g,byte b)=>new Color();}public static class Colors {public static Color White;}}
namespace Windows.Devices.Input {public enum PointerDeviceType {Mouse,Touch,Pen}}
namespace Windows.System {public enum VirtualKey {Control,A,C,Escape}}
namespace Windows.UI.Core {public enum CoreVirtualKeyStates {None,Down}public class CoreWindow {public bool Control;public CoreVirtualKeyStates GetKeyState(VirtualKey k)=>Control?CoreVirtualKeyStates.Down:CoreVirtualKeyStates.None;}}
namespace Windows.ApplicationModel.DataTransfer {public class DataPackage {public string Text;public void SetText(string s){Text=s;}}public static class Clipboard {public static string Text="external-copy";public static int Writes;public static bool Fail;public static void SetContent(DataPackage p){if(Fail)throw new InvalidOperationException();Text=p.Text;Writes++;}}}
namespace CX_RAI.Services {public static class DiagnosticLog {public static int Failures;public static void Write(string c,string e,int status=0,long count=0){if(e=="copy_failed")Failures++;}}}
namespace CX_RAI.Helpers {internal static class MarkdownHelper {internal const string NonSelectableTag="MarkdownNonSelectable";internal class TableCellInfo {internal object Table;internal int Row;}}internal static class MathFormulaRenderer {internal sealed class FormulaInfo {internal string Source;}}}
namespace Windows.UI.Xaml {
 public class Application {public static Application Current=new Application();public Dictionary<string,object> Resources=new Dictionary<string,object>{{"SystemControlHighlightAccentBrush",null},{"SystemControlHighlightAltBaseHighBrush",null}};}
 public class DispatcherTimer {public static DispatcherTimer Last;public TimeSpan Interval;public bool Running;public event EventHandler<object> Tick;public void Start(){Running=true;Last=this;}public void Stop(){Running=false;}public void Fire(){if(Running)Tick?.Invoke(this,null);}}
 public enum FlowDirection {LeftToRight,RightToLeft}public enum FocusState {Pointer}public class RoutedEventArgs:EventArgs {}public delegate void RoutedEventHandler(object s,RoutedEventArgs a);
 public class DependencyObject {public DependencyObject Parent;}
 public class UIElement:DependencyObject {
  public static readonly object PointerPressedEvent=new object(),PointerMovedEvent=new object(),PointerReleasedEvent=new object(),KeyDownEvent=new object();
  readonly Dictionary<object,Delegate> handlers=new Dictionary<object,Delegate>();public bool CaptureAllowed=true,Captured;public bool KeyHandledToo;public int FocusCalls;
  public event PointerEventHandler PointerCanceled,PointerCaptureLost;public event RoutedEventHandler Unloaded;
  public void AddHandler(object e,Delegate d,bool handledToo){handlers[e]=d;if(e==KeyDownEvent)KeyHandledToo=handledToo;}
  public static UIElement PointerOwner; public bool CapturePointer(Pointer p){if(!CaptureAllowed||(PointerOwner!=null&&!ReferenceEquals(PointerOwner,this)))return false; PointerOwner=this;Captured=true;return true;}public void ReleasePointerCapture(Pointer p){if(!ReferenceEquals(PointerOwner,this))return;PointerOwner=null;Captured=false;PointerCaptureLost?.Invoke(this,new PointerRoutedEventArgs(new Point(),p,false,this));}
  public bool Focus(FocusState f){FocusCalls++;return true;}
  public void Send(object e,PointerRoutedEventArgs a){Delegate d;if(handlers.TryGetValue(e,out d))((PointerEventHandler)d)(this,a);}
  public KeyRoutedEventArgs SendKey(VirtualKey k,object source=null){var a=new KeyRoutedEventArgs{Key=k,OriginalSource=source??this};Delegate d;if(handlers.TryGetValue(KeyDownEvent,out d))((KeyEventHandler)d)(this,a);return a;}
  public void LoseCapture(object source){if(ReferenceEquals(PointerOwner,this))PointerOwner=null;Captured=false;PointerCaptureLost?.Invoke(this,new PointerRoutedEventArgs(new Point(),new Pointer(),false,source));}
  public void Unload(){Unloaded?.Invoke(this,new RoutedEventArgs());}
 }
 public class FrameworkElement:UIElement {public double X,Y,ActualWidth=100,ActualHeight=20;public object Tag;public FlowDirection FlowDirection;double WorldX=>X+(Parent is FrameworkElement?((FrameworkElement)Parent).WorldX:0);double WorldY=>Y+(Parent is FrameworkElement?((FrameworkElement)Parent).WorldY:0);public Media.GeneralTransform TransformToVisual(FrameworkElement to){return new Media.GeneralTransform(WorldX-to.WorldX,WorldY-to.WorldY);}}
 public class Window {public static Window Current=new Window();public Windows.UI.Core.CoreWindow CoreWindow=new Windows.UI.Core.CoreWindow();}
}
namespace Windows.UI.Xaml.Media {public class Brush{}public class SolidColorBrush:Brush {public SolidColorBrush(Windows.UI.Color color){}}public class GeneralTransform {double x,y;public GeneralTransform(double a,double b){x=a;y=b;}public Point TransformPoint(Point p)=>new Point(p.X+x,p.Y+y);public Rect TransformBounds(Rect r)=>new Rect(r.X+x,r.Y+y,r.Width,r.Height);}public static class VisualTreeHelper {public static DependencyObject GetParent(DependencyObject o)=>o.Parent;}}
namespace Windows.UI.Xaml.Input {
 public class Pointer {public Windows.Devices.Input.PointerDeviceType PointerDeviceType=Windows.Devices.Input.PointerDeviceType.Mouse;public uint PointerId=7;}
 public delegate void PointerEventHandler(object s,PointerRoutedEventArgs a);public delegate void KeyEventHandler(object s,KeyRoutedEventArgs a);
 public class PointerProperties {public bool IsLeftButtonPressed;}public class PointerPoint {public Point Position;public PointerProperties Properties;}
 public class PointerRoutedEventArgs:EventArgs {public Pointer Pointer;public bool Handled;public object OriginalSource;Point point;bool left;public PointerRoutedEventArgs(Point p,Pointer ptr,bool down,object source){point=p;Pointer=ptr;left=down;OriginalSource=source;}public PointerPoint GetCurrentPoint(UIElement e)=>new PointerPoint{Position=point,Properties=new PointerProperties{IsLeftButtonPressed=left}};}
 public class KeyRoutedEventArgs:EventArgs {public VirtualKey Key;public bool Handled;public object OriginalSource;}
}
namespace Windows.UI.Xaml.Documents {
 public struct TextRange {public int StartIndex,Length;}public class TextHighlighter {public Windows.UI.Xaml.Media.Brush Background,Foreground;public readonly List<TextRange> Ranges=new List<TextRange>();}
 public class Inline:DependencyObject {}public class Run:Inline {public string Text;}public class Span:Inline {public InlineCollection Inlines=new InlineCollection();}public class LineBreak:Inline {}public class InlineCollection:List<Inline>{}public class Block:DependencyObject{}public class Paragraph:Block{public InlineCollection Inlines=new InlineCollection();}
 public enum LogicalDirection {Forward}public class Hyperlink:Span {}
 public class TextPointer {internal TextOwner Owner;public int Offset;public TextPointer(TextOwner owner,int offset){Owner=owner;Offset=offset;}public TextPointer GetPositionAtOffset(int n,LogicalDirection d)=>new TextPointer(Owner,Offset+n);public Rect GetCharacterRect(LogicalDirection d){Owner.GeometryCalls++;int pos=Math.Max(0,Offset-Owner.Base);int row=pos/Owner.Columns,col=pos%Owner.Columns;return new Rect(Owner.FlowDirection==FlowDirection.RightToLeft?(Owner.Columns-col-1)*10:col*10,row*20,10,20);}}
}
namespace Windows.UI.Xaml.Controls {
 public class Panel:FrameworkElement {public List<FrameworkElement> Children=new List<FrameworkElement>();}
 public class Border:FrameworkElement {public FrameworkElement Child;}
 public class ContentControl:FrameworkElement {public object Content;}
 public class ScrollViewer:ContentControl {public double ViewportHeight=80,ScrollableHeight=300,VerticalOffset;public FrameworkElement MovingContent;public bool ChangeView(double? h,double? v,float? z,bool disable){if(v.HasValue){double delta=v.Value-VerticalOffset;VerticalOffset=v.Value;if(MovingContent!=null)MovingContent.Y-=delta;}return true;}}
 public class UserControl:FrameworkElement {public object Content;public bool IsTabStop;}
 public class TextBox:FrameworkElement {}
 public abstract class TextOwner:FrameworkElement {public string Text;public bool RejectPointers,RejectHighlights;public int Base=5,Columns=100,SelectCalls,GeometryCalls;public string SelectedText="";readonly List<TextHighlighter> highlights=new List<TextHighlighter>();public List<TextHighlighter> TextHighlighters{get{if(RejectHighlights)throw new InvalidOperationException("legacy highlight API");return highlights;}}public TextPointer ContentStart{get{if(RejectPointers)throw new InvalidOperationException("legacy pointer API");return new TextPointer(this,Base);}}public TextPointer ContentEnd{get{if(RejectPointers)throw new InvalidOperationException("legacy pointer API");return new TextPointer(this,Base+Text.Length);}}public void Select(TextPointer a,TextPointer b){if(a.Owner!=this||b.Owner!=this||a.Offset>b.Offset)throw new InvalidOperationException("foreign or reverse pointers");SelectedText=Text.Substring(a.Offset-Base,b.Offset-a.Offset);SelectCalls++;}}
 public class TextBlock:TextOwner {public bool IsTextSelectionEnabled=true;public InlineCollection Inlines=new InlineCollection();}
 public class RichTextBlock:TextOwner {public IList<Block> Document;public IList<Block> Blocks=>Document??new List<Block>{new Paragraph{Inlines={new Run{Text=Text}}}};public TextPointer GetPositionFromPoint(Point p)=>p.Y<0?ContentStart:p.Y>ActualHeight?ContentEnd:new TextPointer(this,Base+Math.Max(0,Math.Min(Text.Length,(int)Math.Round(p.X/10))));}
}
namespace Windows.UI.Xaml.Controls.Primitives {public class ButtonBase:FrameworkElement {}public class ScrollBar:FrameworkElement {}}
internal static class Harness {
 static int checks;static void Check(bool p,string m){checks++;if(!p)throw new Exception(m);}
 static Pointer mouse=new Pointer();static void Send(CX_RAI.Helpers.MessageSelectionHost h,object e,double x,double y,bool down,object source=null,Pointer pointer=null){h.Send(e,new PointerRoutedEventArgs(new Point(x,y),pointer??mouse,down,source??h));}
 static void Press(CX_RAI.Helpers.MessageSelectionHost h,double x,double y,object source=null)=>Send(h,UIElement.PointerPressedEvent,x,y,true,source);
 static void Move(CX_RAI.Helpers.MessageSelectionHost h,double x,double y,Pointer p=null)=>Send(h,UIElement.PointerMovedEvent,x,y,true,null,p);
 static void Release(CX_RAI.Helpers.MessageSelectionHost h,double x,double y)=>Send(h,UIElement.PointerReleasedEvent,x,y,false);
  static int Main(){try{Run();ConversationCases();AutoScrollCases();LegacyExportCases();HighlightCases();FormulaCases();Console.WriteLine("PASS: "+checks+" production conversation/table/formula coordinator assertions");return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
  static void HighlightCases(){
   var first=new TextBlock{Text="prefix body",Y=0};var last=new RichTextBlock{Text="last message",Y=40};var root=new Panel();root.Children.Add(first);root.Children.Add(last);
   var host=new CX_RAI.Helpers.MessageSelectionHost(root);Press(host,20,10);Move(host,40,50);Release(host,40,50);
   Check(first.TextHighlighters.Count==1&&last.TextHighlighters.Count==1,"all native owners retain a visible highlight, not only the focused one");
   var start=first.TextHighlighters[0].Ranges.Single();var end=last.TextHighlighters[0].Ranges.Single();
   Check(start.StartIndex==2&&start.Length==9&&end.StartIndex==0&&end.Length==4,"highlight ranges use exact visible character endpoints, not structural TextPointer offsets");
   first.SelectedText="";last.SelectedText="";Check(host.SelectedText=="efix body\nlast","copy retains its own range when native selections change with focus");
   host.ResetSelection();Check(first.TextHighlighters.Count==0&&last.TextHighlighters.Count==0,"reset removes only host-owned persistent highlights");
   var external=new TextHighlighter();first.TextHighlighters.Add(external);Press(host,20,10);Move(host,40,50);Release(host,40,50);host.ResetSelection();
   Check(first.TextHighlighters.Count==1&&ReferenceEquals(first.TextHighlighters[0],external),"selection cleanup preserves unrelated document highlights");
   Windows.Foundation.Metadata.ApiInformation.Highlights=false;first.RejectHighlights=last.RejectHighlights=true;
   Press(host,20,10);Move(host,40,50);Release(host,40,50);Check(host.SelectedText=="efix body\nlast","older systems never call absent TextHighlighters APIs");host.ResetSelection();
   first.RejectHighlights=last.RejectHighlights=false;Windows.Foundation.Metadata.ApiInformation.Highlights=true;
  }
  static void FormulaCases(){
   var formula=new CX_RAI.Helpers.MathFormulaRenderer.FormulaInfo{Source="\\frac{x^2}{2a}"};var top=new TextBlock{Text="x",Y=40};var power=new TextBlock{Text="2",X=10,Y=40};var bottom=new TextBlock{Text="2a",Y=70};
   var layout=new Panel{Tag=formula};layout.Children.Add(top);layout.Children.Add(power);layout.Children.Add(bottom);
   var before=new RichTextBlock{Text="before",Y=0};var after=new RichTextBlock{Text="after",Y=110};var root=new Panel();root.Children.Add(before);root.Children.Add(layout);root.Children.Add(after);
   var host=new CX_RAI.Helpers.MessageSelectionHost(root);Press(host,10,10);Move(host,20,120);Release(host,20,120);
   Check(host.SelectedText=="efore\n$$\\frac{x^2}{2a}$$\naf","fully crossed display formula copies one complete LaTeX expression, not disconnected glyph lines");
   Check(host.CopyableText=="before\n$$\\frac{x^2}{2a}$$\nafter","touch snapshot preserves formula structure with the same source");
   Press(host,10,80);Move(host,20,120);Release(host,20,120);Check(host.SelectedText=="a\naf","selection starting inside a formula retains the exact glyph endpoint");
   Press(host,10,10);Move(host,10,80);Release(host,10,80);Check(host.SelectedText=="efore\nx22","partial formula selections do not insert newline separators between glyphs");
   host.ResetSelection();
  }
  static void LegacyExportCases(){
   object table=new object();
   var left=new TextBlock{Text="not the formatted text",IsTextSelectionEnabled=false,RejectPointers=true,Tag=new CX_RAI.Helpers.MarkdownHelper.TableCellInfo{Table=table,Row=0}};
   left.Inlines.Add(new Run{Text=" leading "});left.Inlines.Add(new Hyperlink{Inlines={new Run{Text="linked"}}});
   var right=new TextBlock{Text="right ",IsTextSelectionEnabled=false,RejectPointers=true,Tag=new CX_RAI.Helpers.MarkdownHelper.TableCellInfo{Table=table,Row=0}};
   var formula=new TextBlock{Text="x squared",IsTextSelectionEnabled=false,RejectPointers=true};
   var root=new Panel();var body=new Panel();body.Children.Add(left);body.Children.Add(right);body.Children.Add(formula);
   body.Children.Add(new Border{Tag=CX_RAI.Helpers.MarkdownHelper.NonSelectableTag,Child=new TextBlock{Text="copy button chrome",RejectPointers=true}});
   root.Children.Add(new Border{Tag=CX_RAI.Helpers.MessageSelectionHost.ContentTag,Child=body});
   var paragraphs=new RichTextBlock{RejectPointers=true,Document=new List<Block>{new Paragraph(),new Paragraph(),new Paragraph{Inlines={new Span{Inlines={new Run{Text=" body "},new LineBreak(),new Run{Text="tail "}}}}},new Paragraph()}};
   root.Children.Add(new Border{Tag=CX_RAI.Helpers.MessageSelectionHost.ContentTag,Child=paragraphs});
   var host=new CX_RAI.Helpers.MessageSelectionHost{Content=root};
   Check(host.CopyableText==" leading linked\tright \nx squared\n\n\n\n body \ntail \n","legacy copy includes disabled table/formula owners, formatted links and exact empty paragraphs without pointer APIs");
   Check(!host.HasSelection&&UIElement.PointerOwner==null,"snapshot export never captures or selects native text");
  }
  static void AutoScrollCases(){
   var first=new RichTextBlock{Text="start",Y=20};var last=new RichTextBlock{Text="end",Y=160};
   var root=new Panel();root.Children.Add(first);root.Children.Add(last);
   var host=new CX_RAI.Helpers.MessageSelectionHost(root);var viewport=new ScrollViewer{MovingContent=host};host.Parent=viewport;first.Parent=host;last.Parent=host;
   Press(host,10,30);Move(host,10,160);var timer=DispatcherTimer.Last;
   Check(host.HasSelection&&timer!=null&&timer.Running,"cross-message drag starts edge scrolling");
   timer.Fire();timer.Fire();Check(viewport.VerticalOffset>0&&host.SelectedText=="tart\nend","stationary pointer extends selection through scroll viewport");
   Release(host,10,160);Check(!timer.Running,"release stops selection autoscroll");
   Press(host,10,30);Move(host,10,160);host.ResetSelection();Check(!timer.Running,"navigation stops selection autoscroll");
   var spaces=new Panel();spaces.Children.Add(new TextBlock{Text=" ",Y=0});spaces.Children.Add(new TextBlock{Text=" ",Y=40});
   var white=new CX_RAI.Helpers.MessageSelectionHost(spaces);Window.Current.CoreWindow.Control=true;white.SendKey(VirtualKey.A);white.SendKey(VirtualKey.C);
   Check(Windows.ApplicationModel.DataTransfer.Clipboard.Text==" \n ","whitespace-only exact ranges can be copied");
  }
  static void ConversationCases(){
   var first=new TextBlock{Text="hello ",Y=0};
   var second=new RichTextBlock{Text="reply",Y=35};
   object table=new object();
   var left=new TextBlock{Text="cell",Y=70,ActualWidth=40,Tag=new CX_RAI.Helpers.MarkdownHelper.TableCellInfo{Table=table,Row=0}};
   var right=new TextBlock{Text="value",X=60,Y=70,ActualWidth=50,Tag=new CX_RAI.Helpers.MarkdownHelper.TableCellInfo{Table=table,Row=0}};
   var body=new Panel();body.Children.Add(second);body.Children.Add(left);body.Children.Add(right);
   body.Children.Add(new Border{Tag=CX_RAI.Helpers.MarkdownHelper.NonSelectableTag,Child=new TextBlock{Text="formula/code chrome",Y=95}});
   var root=new Panel();root.Children.Add(new Border{Tag=CX_RAI.Helpers.MessageSelectionHost.ContentTag,Child=first});
   root.Children.Add(new TextBlock{Text="metadata must not be copied",Y=23});
   root.Children.Add(new Border{Tag=CX_RAI.Helpers.MessageSelectionHost.ContentTag,Child=body});
   var host=new CX_RAI.Helpers.MessageSelectionHost{Content=root};
   var last=new RichTextBlock{Text=" next ",Y=110};root.Children.Add(new Border{Tag=CX_RAI.Helpers.MessageSelectionHost.ContentTag,Child=last});
   Press(host,20,10);Move(host,40,120);Release(host,40,120);
   Check(host.SelectedText=="llo \n\nreply\ncell\tvalue\n\n nex","cross-message character endpoints, spaces, table columns and metadata exclusion");
   Press(host,40,120);Move(host,20,10);Release(host,20,10);
   Check(host.SelectedText=="llo \n\nreply\ncell\tvalue\n\n nex","reverse cross-message drag preserves exact endpoints");
   Window.Current.CoreWindow.Control=true;host.SendKey(VirtualKey.C);
   Check(Windows.ApplicationModel.DataTransfer.Clipboard.Text==host.SelectedText,"conversation Ctrl+C uses the same precise range");
   Press(host,20,80);Move(host,40,120);Release(host,40,120);
   Check(host.SelectedText=="ll\tvalue\n\n nex","selection can begin inside a table cell and end inside another message");
   host.SendKey(VirtualKey.A);Check(host.SelectedText=="hello \n\nreply\ncell\tvalue\n\n next ","Ctrl+A retains message boundary and leading/trailing whitespace");
   Check(host.CopyableText=="hello \n\nreply\ncell\tvalue\n\n next ","touch copy snapshot preserves rendered message boundaries and table tabs without changing the clipboard");
   Check(host.HasSelection&&host.SelectedText=="hello \n\nreply\ncell\tvalue\n\n next ","export does not destroy an existing precise selection");
   last.Parent=host;
   host.SendKey(VirtualKey.A);host.RetainSelection(last);last.Text="new live content";
   Check(host.SelectedText=="hello \n\nreply\ncell\tvalue\n\n next ","replacing a selected live reply retains the exact original copy range");
   var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
   Check(((System.Collections.IList)host.GetType().GetField("parts",flags).GetValue(host)).Count==0&&host.GetType().GetField("anchor",flags).GetValue(host)==null,"retained copy range releases all retired native owners and anchor pointers");
   host.ResetSelection(retainCopyRange:true);Check(host.HasSelection&&host.SelectedText.Contains(" next "),"completion repaint preserves the original retained range");
   host.ResetSelection();Check(!host.HasSelection&&host.SelectedText==null,"navigation clears pointers to retired message trees");
   root.Children.Clear();var replacement=new RichTextBlock{Text="replacement",Y=0};root.Children.Add(new Border{Tag=CX_RAI.Helpers.MessageSelectionHost.ContentTag,Child=replacement});
   host.SendKey(VirtualKey.A);Check(host.SelectedText=="replacement","next interaction recollects current message owners");
   host.IsSelectionEnabled=false;host.ResetSelection();Press(host,0,10);Move(host,60,10);Release(host,60,10);
   Check(!host.HasSelection&&!host.SendKey(VirtualKey.A).Handled,"legacy compatibility can leave selection native");
  }
 static void Run(){
  var before=new RichTextBlock{Text="before",X=0,Y=0};var after=new RichTextBlock{Text="after",X=0,Y=110};object table=new object();
  var cells=new[]{new TextBlock{Text="A",X=0,Y=35},new TextBlock{Text="B",X=60,Y=35},new TextBlock{Text="x",X=0,Y=65},new TextBlock{Text="y",X=60,Y=65}};
  for(int i=0;i<cells.Length;i++){cells[i].ActualWidth=40;cells[i].Tag=new CX_RAI.Helpers.MarkdownHelper.TableCellInfo{Table=table,Row=i/2};}
  var grid=new Panel();grid.Children.AddRange(cells);var root=new Panel();root.Children.Add(before);root.Children.Add(new ContentControl{Content=new Border{Child=new UserControl{Content=grid}}});root.Children.Add(after);
  var h=new CX_RAI.Helpers.MessageSelectionHost(root);Check(h.IsTabStop,"discover logical table inside unloaded UserControl");Check(h.KeyHandledToo,"native handled keyboard copy is observed");
  Press(h,10,10);Move(h,20,120);Release(h,30,120);Check(h.SelectedText=="efore\nA\tB\nx\ty\naft","release endpoint and table separators retained"); Press(h,10,10);Check(before.CapturePointer(new Pointer()),"native owner holds initial capture");Move(h,30,120);Check(h.Captured&&!before.Captured&&h.HasSelection,"host takes over native mouse capture across owners");Release(h,30,120);Check(UIElement.PointerOwner==null,"cross-owner release leaves no capture owner");Check(h.HasSelection&&!h.Captured,"release keeps range and drops capture");Check(Windows.ApplicationModel.DataTransfer.Clipboard.Writes==0,"drag never writes external clipboard");
  Window.Current.CoreWindow.Control=true;Check(h.SendKey(VirtualKey.C).Handled,"cross-range Ctrl+C handled");Check(Windows.ApplicationModel.DataTransfer.Clipboard.Text==h.SelectedText,"Ctrl+C copies all owners");
  Press(h,30,120);Move(h,10,10);Release(h,10,10);Check(h.SelectedText=="efore\nA\tB\nx\ty\naft","reverse selection equals forward selection");
  Move(h,70,75);Check(h.SelectedText=="efore\nA\tB\nx\ty\naft","movement after release leaves selection unchanged");
  Press(h,10,10);Move(h,30,120);Move(h,70,45);Check(h.SelectedText=="efore\nA\tB","shrinking clears retired tail owners");Check(after.SelectedText==""&&cells[2].SelectedText=="","shrinking clears native tail highlight");
  int selections=before.SelectCalls+after.SelectCalls+cells.Sum(c=>c.SelectCalls);int geometry=cells.Sum(c=>c.GeometryCalls);for(int i=0;i<1500;i++)Move(h,70,45);Check(before.SelectCalls+after.SelectCalls+cells.Sum(c=>c.SelectCalls)==selections,"stationary moves avoid repeated selection updates");Check(cells.Sum(c=>c.GeometryCalls)==geometry,"stationary moves reuse glyph geometry");
  h.LoseCapture(cells[0]);Move(h,30,120);Release(h,30,120);Check(h.SelectedText=="efore\nA\tB\nx\ty\naft","child capture loss does not cancel host drag");
  Check(h.SendKey(VirtualKey.A).Handled&&h.SelectedText=="before\nA\tB\nx\ty\nafter","Ctrl+A full message including table");
  Check(h.SendKey(VirtualKey.Escape).Handled&&!h.HasSelection&&h.SelectedText==null,"escape clears coordinator and highlights");
  Press(h,0,10);Move(h,20,10);Release(h,20,10);Check(h.SelectedText==null&&!h.HasSelection,"same owner stays native");
  h.CaptureAllowed=false;Press(h,0,10);Move(h,20,120);Release(h,20,120);Check(h.SelectedText==null&&!h.HasSelection,"capture failure safely remains native");h.CaptureAllowed=true;
  var touch=new Pointer{PointerDeviceType=Windows.Devices.Input.PointerDeviceType.Touch};Send(h,UIElement.PointerPressedEvent,0,10,true,h,touch);Move(h,30,120,touch);Check(!h.HasSelection,"touch manipulation remains native");
  foreach(var interactive in new DependencyObject[]{new Windows.UI.Xaml.Controls.Primitives.ButtonBase(),new TextBox(),new Windows.UI.Xaml.Controls.Primitives.ScrollBar(),new Hyperlink()}){Press(h,0,10,interactive);Move(h,30,120);Release(h,30,120);Check(!h.HasSelection,"interactive control is not captured");}
  Press(h,0,10);Move(h,30,120,new Pointer{PointerId=9});Check(!h.HasSelection,"foreign pointer ignored");Move(h,30,120);Send(h,UIElement.PointerMovedEvent,30,120,false);Check(!h.Captured&&h.HasSelection,"lost button releases capture without discarding completed selection");
  Windows.ApplicationModel.DataTransfer.Clipboard.Fail=true;Check(h.SendKey(VirtualKey.C).Handled&&CX_RAI.Services.DiagnosticLog.Failures==1,"busy clipboard cannot crash keyboard copy");Windows.ApplicationModel.DataTransfer.Clipboard.Fail=false;
  h.Unload();Check(!h.HasSelection&&!h.Captured&&h.SelectedText==null,"unload releases selection and capture");
  var longCell=new TextBlock{Text="0123456789ABCDEFGHIJ",Columns=10,ActualHeight=40,Y=35};var flow=new RichTextBlock{Text="tail",Y=100};var wrapped=new Panel();wrapped.Children.Add(longCell);wrapped.Children.Add(flow);var wh=new CX_RAI.Helpers.MessageSelectionHost(wrapped);
  Press(wh,20,65);Move(wh,20,110);Release(wh,20,110);Check(wh.SelectedText=="CDEFGHIJ\nta","wrapped cell uses correct native line and offset");
  var rtl=new TextBlock{Text="ABCD",Columns=4,FlowDirection=FlowDirection.RightToLeft,Y=35};var rp=new Panel();rp.Children.Add(rtl);rp.Children.Add(flow);var rh=new CX_RAI.Helpers.MessageSelectionHost(rp);Press(rh,30,45);Move(rh,20,110);Release(rh,20,110);Check(rh.SelectedText=="BCD\nta","RTL trailing boundary excludes first glyph");Press(rh,40,45);Move(rh,20,110);Release(rh,20,110);Check(rh.SelectedText=="ABCD\nta","RTL leading boundary retains first glyph");
  var single=new CX_RAI.Helpers.MessageSelectionHost(new RichTextBlock{Text="one"});Check(!single.IsTabStop,"single owner adds no keyboard focus stop");
 }
}
