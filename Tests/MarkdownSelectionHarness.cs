using System;
using System.Collections.Generic;
using System.Linq;
namespace Windows.Foundation.Metadata {public static class ApiInformation {public static bool IsPropertyPresent(string t,string p){return true;}}}
namespace Windows.System {public enum VirtualKeyModifiers {None,Control}}
namespace Windows.UI.Xaml.Input {
 public class WheelPoint {public WheelPoint Properties=>this;public int MouseWheelDelta;public bool IsHorizontalMouseWheel;}
 public class WheelArgs:EventArgs {public bool Handled;public Windows.System.VirtualKeyModifiers KeyModifiers;public WheelPoint Point=new WheelPoint();public WheelPoint GetCurrentPoint(object relative)=>Point;}
}
namespace Windows.UI.Xaml.Media {public static class VisualTreeHelper {public static FrameworkElement GetParent(FrameworkElement element)=>element is Controls.ScrollViewer viewer?viewer.Parent:null;}}
namespace Windows.ApplicationModel.DataTransfer {public class DataPackage {public string Text;public void SetText(string t){Text=t;}} public static class Clipboard {public static string Text;public static void SetContent(DataPackage p){Text=p.Text;}}}
namespace Windows.UI {public struct Color {public static Color FromArgb(byte a,byte r,byte g,byte b){return new Color();}} public static class Colors {public static Color Black,White,Gray,Transparent;}}
namespace Windows.UI.Text {public enum FontStyle {Normal,Italic} public enum TextDecorations {None,Strikethrough} public struct FontWeight {public int Value;} public static class FontWeights {public static FontWeight Normal=new FontWeight{Value=400},SemiBold=new FontWeight{Value=600},Bold=new FontWeight{Value=700};}}
namespace Windows.UI.Xaml.Media {public class Brush {}public class SolidColorBrush:Brush {public SolidColorBrush(Windows.UI.Color c){}} public class FontFamily {public string Source;public FontFamily(string s){Source=s;}}}
namespace Windows.UI.Xaml {
 public enum FontVariants {Normal,Superscript,Subscript} public enum Orientation {Vertical,Horizontal}
 public enum TextWrapping {Wrap,NoWrap} public enum TextAlignment {Left,Center} public enum HorizontalAlignment {Left,Right,Center,Stretch} public enum VerticalAlignment {Top,Center} public enum Visibility {Visible,Collapsed} public enum GridUnitType {Auto,Star}
 public struct Thickness {public double Left,Top,Right,Bottom;public Thickness(double v):this(v,v,v,v){}public Thickness(double l,double t,double r,double b){Left=l;Top=t;Right=r;Bottom=b;}}
 public struct GridLength {public double Value;public GridLength(double v){Value=v;}public GridLength(double v,GridUnitType t){Value=v;}public static GridLength Auto=new GridLength(0);}
 public class RoutedEventArgs:EventArgs{} public class Size {public double Width;} public class SizeChangedEventArgs:EventArgs {public Size NewSize=new Size();}
 public class FrameworkElement {public static readonly object StyleProperty=new object();public object Tag;public Thickness Margin,Padding,BorderThickness;public double Width,Height,MinWidth,MaxHeight;public Media.Brush Background,Foreground,BorderBrush;public double FontSize;public Media.FontFamily FontFamily;public TextWrapping TextWrapping;public Windows.UI.Text.FontWeight FontWeight;public Windows.UI.Text.FontStyle FontStyle;public HorizontalAlignment HorizontalAlignment;public VerticalAlignment VerticalAlignment;public Visibility Visibility;public bool IsHitTestVisible;}
 public class Application {public static Application Current=new Application();public Dictionary<string,object> Resources=new Dictionary<string,object>{{"SystemControlForegroundBaseHighBrush",new Media.Brush()},{"SystemControlForegroundBaseLowBrush",new Media.Brush()},{"SystemControlBackgroundBaseMediumLowBrush",new Media.Brush()},{"SystemControlBackgroundBaseLowBrush",new Media.Brush()},{"SystemControlForegroundBaseMediumBrush",new Media.Brush()}};}
}
namespace CX_RAI.Helpers {
 internal static class MermaidRenderer {
  internal static List<string> Calls = new List<string>();
  internal static Windows.UI.Xaml.FrameworkElement Create(string code, Windows.UI.Xaml.FrameworkElement source) { Calls.Add(code); return source; }
 }
}
namespace Windows.UI.Xaml.Documents {
 public static class Typography {public static void SetVariants(Run r,Windows.UI.Xaml.FontVariants v){r.Variant=v;}}
 public class TextElement {public double FontSize;public Windows.UI.Text.FontWeight FontWeight;public Windows.UI.Text.FontStyle FontStyle;public Windows.UI.Text.TextDecorations TextDecorations;public Windows.UI.Xaml.Media.FontFamily FontFamily;public Windows.UI.Xaml.Media.Brush Foreground;}
 public class Inline:TextElement {} public class InlineCollection:List<Inline>{} public class Run:Inline {public string Text;public Windows.UI.Xaml.FontVariants Variant;}public class Hyperlink:Inline {public Uri NavigateUri;public InlineCollection Inlines=new InlineCollection();}public class Block:TextElement {public Windows.UI.Xaml.Thickness Margin;}public class Paragraph:Block {public InlineCollection Inlines=new InlineCollection();}
}
namespace Windows.UI.Xaml.Controls {
 using Windows.UI.Xaml; using Windows.UI.Xaml.Documents;
 public class StackPanel:FrameworkElement {public Orientation Orientation;public List<FrameworkElement> Children=new List<FrameworkElement>();}
 public class TextBlock:FrameworkElement {public bool IsTextSelectionEnabled;public TextAlignment TextAlignment;public InlineCollection Inlines=new InlineCollection();string text;public string Text {get{return text;}set{text=value;Inlines.Clear();Inlines.Add(new Run{Text=value});}}}
 public class RichTextBlock:FrameworkElement {public bool IsTextSelectionEnabled;public List<Block> Blocks=new List<Block>();}
 public class Border:FrameworkElement {public FrameworkElement Child;}
 public class Grid:FrameworkElement {public event EventHandler<Input.WheelArgs> PointerWheelChanged;public bool Wheel(int delta){var args=new Input.WheelArgs();args.Point.MouseWheelDelta=delta;PointerWheelChanged?.Invoke(this,args);return args.Handled;}public List<FrameworkElement> Children=new List<FrameworkElement>();public List<ColumnDefinition> ColumnDefinitions=new List<ColumnDefinition>();public List<RowDefinition> RowDefinitions=new List<RowDefinition>();public event EventHandler<SizeChangedEventArgs> SizeChanged;public void Resize(double width){SizeChanged?.Invoke(this,new SizeChangedEventArgs{NewSize=new Size{Width=width}});}public static void SetColumn(FrameworkElement e,int c){}public static void SetRow(FrameworkElement e,int r){}public static void SetRowSpan(FrameworkElement e,int r){}}
 public class ColumnDefinition {public GridLength Width;}public class RowDefinition {public GridLength Height;}
 public enum ScrollBarVisibility {Auto,Disabled} public enum ScrollMode {Auto,Disabled,Enabled}
 public class ScrollViewer:FrameworkElement {public FrameworkElement Parent,Content;public HorizontalAlignment HorizontalContentAlignment;public ScrollBarVisibility HorizontalScrollBarVisibility,VerticalScrollBarVisibility;public ScrollMode HorizontalScrollMode,VerticalScrollMode;public double ScrollableWidth,ScrollableHeight,HorizontalOffset,VerticalOffset;public int ChangeViewCalls;public event EventHandler<SizeChangedEventArgs> SizeChanged;public void Resize(double width){SizeChanged?.Invoke(this,new SizeChangedEventArgs{NewSize=new Size{Width=width}});if(Content is Grid grid)grid.Resize(grid.Width);}public bool ChangeView(double? horizontal,double? vertical,float? zoom,bool disableAnimation){ChangeViewCalls++;if(horizontal.HasValue)HorizontalOffset=horizontal.Value;if(vertical.HasValue)VerticalOffset=vertical.Value;return true;}}
 public class Control:FrameworkElement {public static readonly object BackgroundProperty=new object(),ForegroundProperty=new object(),BorderThicknessProperty=new object();public double MinHeight;public int ClearedValues;public void ClearValue(object property){ClearedValues++;if(property==BackgroundProperty)Background=null;else if(property==ForegroundProperty)Foreground=null;else if(property==BorderThicknessProperty)BorderThickness=new Thickness(0);}}
 public class Button:Control {public object Content;public event EventHandler<RoutedEventArgs> Click;public void Invoke(){if(Click!=null)Click(this,new RoutedEventArgs());}}
}
namespace CX_RAI.Models {public static class ServerConfig {public static bool Get14393CompatibilityModeEnabled(){return false;}}}
namespace CX_RAI.Services {
 public static class UiStyleService {public static bool IsMdl2;public static bool IsCurrent=>!IsMdl2;}
 public static class AppThemeService {public static bool IsDarkThemeActive(){return false;}}
 public static class Windows11VisualStyleService {
  public static void StyleMarkdownCard(Windows.UI.Xaml.Controls.Border card){}
  public static void StyleRoundedControl(Windows.UI.Xaml.Controls.Button button){}
 }
}
// Native resource expression and dispatcher behavior run in NewChatRichNativeHarness.
namespace CX_RAI.Helpers {internal static class Mdl2ThemeResources {internal static T Apply<T>(T element,params string[] assignments) where T:Windows.UI.Xaml.FrameworkElement{return element;}}}
class MarkdownSelectionHarness {
 static int checks; static void Check(bool v,string m){checks++;if(!v)throw new Exception(m);}
 static string InlineText(Windows.UI.Xaml.Documents.InlineCollection inlines){return string.Concat(inlines.Select(i=>i is Windows.UI.Xaml.Documents.Run ? ((Windows.UI.Xaml.Documents.Run)i).Text : InlineText(((Windows.UI.Xaml.Documents.Hyperlink)i).Inlines)));}
 static string FlowText(Windows.UI.Xaml.Controls.RichTextBlock f){return string.Join("\n",f.Blocks.Cast<Windows.UI.Xaml.Documents.Paragraph>().Select(p=>InlineText(p.Inlines)));}
 static void RenderCases(){
  var plain=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("line one\nline two\n\nline four");
  Check(plain.Children.Count==1,"source lines must share one selection owner");
  var flow=(Windows.UI.Xaml.Controls.RichTextBlock)plain.Children[0];
  Check(flow.IsTextSelectionEnabled,"rich text selection enabled");Check(flow.Blocks.Count==4,"line and blank boundaries retained");Check(FlowText(flow)=="line one\nline two\n\nline four","rendered content retained");
  var rich=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("# Title\n**bold** and *italic*\n- bullet\n1. ordered\n- [x] done\n> quote one\n> quote two");
  Check(rich.Children.Count==1,"headings, lists and quotes share continuous selection");
  flow=(Windows.UI.Xaml.Controls.RichTextBlock)rich.Children[0];
  Check(FlowText(flow)=="Title\nbold and italic\n• bullet\n1. ordered\n☑ done\nquote one\nquote two","markers and quote lines retained");
  Check(flow.Blocks[0].FontWeight.Value==700&&flow.Blocks[0].FontSize==24,"heading style retained");
  var paragraph=(Windows.UI.Xaml.Documents.Paragraph)flow.Blocks[1];
  Check(((Windows.UI.Xaml.Documents.Run)paragraph.Inlines[0]).FontWeight.Value==700,"bold inline retained");
  Check(paragraph.Inlines.OfType<Windows.UI.Xaml.Documents.Run>().Any(i=>i.FontStyle==Windows.UI.Text.FontStyle.Italic),"italic inline retained");
  flow=(Windows.UI.Xaml.Controls.RichTextBlock)CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("[link](https://example.com/a) https://example.com/end").Children[0];
  Check(FlowText(flow)=="link https://example.com/end","links do not lose first/last characters");
  paragraph=(Windows.UI.Xaml.Documents.Paragraph)flow.Blocks[0];
  Check(paragraph.Inlines.OfType<Windows.UI.Xaml.Documents.Hyperlink>().Count()==2,"safe links stay interactive");
  flow=(Windows.UI.Xaml.Controls.RichTextBlock)CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("[safe label](javascript:bad)\n![missing](https://example.com/img)").Children[0];
  Check(FlowText(flow)=="safe label\n![missing](https://example.com/img)","unsupported links and image placeholders stay readable");
  Check(!flow.Blocks.Cast<Windows.UI.Xaml.Documents.Paragraph>().Any(p=>p.Inlines.OfType<Windows.UI.Xaml.Documents.Hyperlink>().Any()),"unsafe URI is not active");
  var mixed=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("before\n~~~csharp\nint a = 1;\nint b = 2;\n~~~\nafter\n| A | B |\n|---|---|\n| x | y |\nend");
  Check(mixed.Children.Count==5,"special cards preserve selection flows on either side");
  Check(mixed.Children[0] is Windows.UI.Xaml.Controls.RichTextBlock&&mixed.Children[2] is Windows.UI.Xaml.Controls.RichTextBlock&&mixed.Children[4] is Windows.UI.Xaml.Controls.RichTextBlock,"prose resumes after cards");
  var border=(Windows.UI.Xaml.Controls.Border)mixed.Children[1];var panel=(Windows.UI.Xaml.Controls.Grid)border.Child;var header=(Windows.UI.Xaml.Controls.Grid)panel.Children[0];
  ((Windows.UI.Xaml.Controls.Button)header.Children[2]).Invoke();
  Check(Windows.ApplicationModel.DataTransfer.Clipboard.Text=="int a = 1;\nint b = 2;","code copy uses original complete code");
  Check(mixed.Children[3] is Windows.UI.Xaml.Controls.ScrollViewer,"table scrolling preserved");
  var table=(Windows.UI.Xaml.Controls.ScrollViewer)mixed.Children[3];var tableGrid=(Windows.UI.Xaml.Controls.Grid)table.Content;
  var outer=new Windows.UI.Xaml.Controls.ScrollViewer{VerticalScrollMode=Windows.UI.Xaml.Controls.ScrollMode.Enabled,ScrollableHeight=500,VerticalOffset=100};table.Parent=outer;table.ScrollableWidth=68;
  Check(tableGrid.Wheel(-120)&&table.HorizontalOffset==48&&outer.VerticalOffset==100,"first wheel is horizontal only");
  Check(tableGrid.Wheel(-120)&&table.HorizontalOffset==68&&outer.VerticalOffset==100,"last partial horizontal step stays in table");
  Check(tableGrid.Wheel(-120)&&table.HorizontalOffset==68&&outer.VerticalOffset==148,"right edge hands next wheel to conversation");
  Check(tableGrid.Wheel(120)&&tableGrid.Wheel(120)&&table.HorizontalOffset==0&&outer.VerticalOffset==148,"reverse wheel stays horizontal to left edge");
  Check(tableGrid.Wheel(120)&&outer.VerticalOffset==100,"left edge hands wheel up to conversation");table.ScrollableWidth=0;
  Check(!tableGrid.Wheel(-120),"fitting table leaves wheel untouched");
  table.ChangeViewCalls=0;
  var tableFirst=tableGrid.Children[0];table.VerticalOffset=400;
  table.Resize(1152);
  Check(table.HorizontalScrollMode==Windows.UI.Xaml.Controls.ScrollMode.Disabled&&table.HorizontalScrollBarVisibility==Windows.UI.Xaml.Controls.ScrollBarVisibility.Disabled,"A complete table must not consume vertical wheel input for horizontal scrolling");
  Check(tableGrid.Width==1152&&tableGrid.ColumnDefinitions.All(c=>Math.Abs(c.Width.Value-575)<0.001),"A complete table stretches its existing wrapped cells to the exact viewport");
  table.Resize(160);
  Check(table.HorizontalScrollMode==Windows.UI.Xaml.Controls.ScrollMode.Enabled&&table.HorizontalScrollBarVisibility==Windows.UI.Xaml.Controls.ScrollBarVisibility.Auto&&tableGrid.Width==202,"A genuinely overflowing table must retain horizontal access to every column");
  Check(table.VerticalScrollMode==Windows.UI.Xaml.Controls.ScrollMode.Disabled&&table.VerticalScrollBarVisibility==Windows.UI.Xaml.Controls.ScrollBarVisibility.Disabled,"The nested table must never become the vertical page scroller");
  table.HorizontalOffset=32;table.Resize(800);
  Check(table.HorizontalOffset==0&&table.ChangeViewCalls==1&&table.VerticalOffset==400,"Growing the viewport must clear a stale horizontal offset without moving the page vertically");
  Check(ReferenceEquals(tableFirst,tableGrid.Children[0]),"Responsive table sizing must retain existing cell objects and selection owners");
  table.Resize(201.5);
  Check(table.HorizontalScrollMode==Windows.UI.Xaml.Controls.ScrollMode.Disabled,"Subpixel table rounding must not enable horizontal wheel drift");
  double stableWidth=tableGrid.Width;
  foreach(double invalid in new[]{0d,-1d,double.NaN,double.PositiveInfinity})table.Resize(invalid);
  Check(tableGrid.Width==stableWidth,"Invalid layout widths must not poison the table extent");
  for(int resize=0;resize<20;resize++){table.Resize(resize%2==0?160:1120);Check(ReferenceEquals(tableGrid,table.Content)&&ReferenceEquals(tableFirst,tableGrid.Children[0]),"Repeated resize must keep table content, copy metadata and selection containers alive");}
  flow=(Windows.UI.Xaml.Controls.RichTextBlock)CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("~~strike~~ \u0060inline\u0060 $a+b$").Children[0];
  Check(FlowText(flow)=="strike inline a+b","inline code and math retain visible text");
  paragraph=(Windows.UI.Xaml.Documents.Paragraph)flow.Blocks[0];
  Check(paragraph.Inlines.OfType<Windows.UI.Xaml.Documents.Run>().Any(i=>i.TextDecorations==Windows.UI.Text.TextDecorations.Strikethrough),"strike retained");
  for(int i=1;i<=150;i++){
   string body=string.Join("\n",Enumerable.Range(0,i).Select(n=>"sentence "+n));var result=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(body);Check(result.Children.Count==1,"long answers keep one selection owner");Check(FlowText((Windows.UI.Xaml.Controls.RichTextBlock)result.Children[0])==body,"long answer does not lose lines");
  }
 }
 static IEnumerable<Windows.UI.Xaml.FrameworkElement> Elements(Windows.UI.Xaml.FrameworkElement e){
  yield return e;
  IEnumerable<Windows.UI.Xaml.FrameworkElement> children=Enumerable.Empty<Windows.UI.Xaml.FrameworkElement>();
  if(e is Windows.UI.Xaml.Controls.StackPanel)children=((Windows.UI.Xaml.Controls.StackPanel)e).Children;
  else if(e is Windows.UI.Xaml.Controls.Grid)children=((Windows.UI.Xaml.Controls.Grid)e).Children;
  else if(e is Windows.UI.Xaml.Controls.Border)children=new[]{((Windows.UI.Xaml.Controls.Border)e).Child};
  else if(e is Windows.UI.Xaml.Controls.ScrollViewer)children=new[]{((Windows.UI.Xaml.Controls.ScrollViewer)e).Content};
  foreach(var child in children.Where(c=>c!=null))foreach(var nested in Elements(child))yield return nested;
 }
 static void MathAndStreamCases(){
  var math=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("$$\\frac{-b+\\sqrt{b^2-4ac}}{2a}$$");
  Check(math.Children.Count==1&&math.Children[0] is Windows.UI.Xaml.Controls.Border,"display math uses a native layout card");
  var nodes=Elements(math).ToList();
  Check(nodes.Any(node=>node.Tag is CX_RAI.Helpers.MathFormulaRenderer.FormulaInfo info&&info.Source=="\\frac{-b+\\sqrt{b^2-4ac}}{2a}"),"display math retains its original source for cross-message character selection");
  Check(nodes.OfType<Windows.UI.Xaml.Controls.Grid>().Any(g=>g.RowDefinitions.Count==3),"fraction has separate numerator/bar/denominator rows");
  Check(nodes.OfType<Windows.UI.Xaml.Controls.Border>().Any(b=>b.BorderThickness.Top==1),"root has a radicand overbar");
  Check(nodes.OfType<Windows.UI.Xaml.Controls.TextBlock>().Any(t=>t.Text=="2"&&t.FontSize<12),"superscript is scaled separately");
  Check(nodes.OfType<Windows.UI.Xaml.Controls.TextBlock>().Where(t=>t.FontFamily!=null&&t.FontFamily.Source=="Cambria Math").All(t=>t.IsTextSelectionEnabled),"native formula glyphs stay selectable");
  nodes.OfType<Windows.UI.Xaml.Controls.Button>().Single().Invoke();
  Check(Windows.ApplicationModel.DataTransfer.Clipboard.Text=="\\frac{-b+\\sqrt{b^2-4ac}}{2a}","formula copy retains exact original LaTeX");
  var inline=(Windows.UI.Xaml.Controls.RichTextBlock)CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("$2x^2 + a_{ij} + \\frac{1}{2}$").Children[0];
  var runs=((Windows.UI.Xaml.Documents.Paragraph)inline.Blocks[0]).Inlines.OfType<Windows.UI.Xaml.Documents.Run>().ToList();
  Check(runs.Any(r=>r.Text=="2"&&r.Variant==Windows.UI.Xaml.FontVariants.Superscript),"numeric-leading inline math and powers render");
  Check(runs.Where(r=>r.Text=="i"||r.Text=="j").All(r=>r.Variant==Windows.UI.Xaml.FontVariants.Subscript),"grouped subscript uses native typography");
  Check(FlowText(inline)=="2x2 + aij + 1\u20442","inline fractions use selectable slashed fraction glyphs, not raw commands");
  inline=(Windows.UI.Xaml.Controls.RichTextBlock)CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("cost $5 and $10; \\(\\alpha \\leq \\infty\\)").Children[0];
  Check(FlowText(inline)=="cost $5 and $10; \u03b1 \u2264 \u221e","currency stays literal and parenthesized math recognizes commands");
  inline=(Windows.UI.Xaml.Controls.RichTextBlock)CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("$\\unknown{x}$").Children[0];
  Check(FlowText(inline).Contains("\\unknown"),"unsupported math commands remain visible");
  var incomplete=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("$$\\frac{a}{b",isStreaming:true);
  Check(incomplete.Children[0] is Windows.UI.Xaml.Controls.Border,"unfinished display math renders during streaming");
  Check(CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("$$\\frac{a}{b").Children[0] is Windows.UI.Xaml.Controls.RichTextBlock,"finished malformed math stays literal");
  Check(CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("\\[x^2\n+ y^2\\]").Children[0] is Windows.UI.Xaml.Controls.Border,"multiline closing delimiter may share the last math line");
  foreach(string source in new[]{"$$\\frac{a^2+\\sqrt{b}}{c_1}$$","\\[\\sum_{i=0}^{n} i\\]","```text\n$$not math$$\n```"})
   for(int n=1;n<=source.Length;n++){var result=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(source.Substring(0,n),isStreaming:true);Check(result!=null,"every ordinary formula/code prefix renders");}
  string table="| A | B | C |\n|---|---|---|\n| alpha | beta | gamma |\n| next";
  var live=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(table,isStreaming:true);
  Check(live.Children.Count==1&&live.Children[0] is Windows.UI.Xaml.Controls.ScrollViewer,"partial final row stays in its live table");
  var grid=(Windows.UI.Xaml.Controls.Grid)((Windows.UI.Xaml.Controls.ScrollViewer)live.Children[0]).Content;
  Check(grid.Children.Count==9,"partial live row has padded cells");
  Check(InlineText(((Windows.UI.Xaml.Controls.TextBlock)((Windows.UI.Xaml.Controls.Border)grid.Children[6]).Child).Inlines)=="next","partial row text is visible immediately");
  var finished=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(table);
  Check(finished.Children.Count==2,"nonstreaming malformed table row is not silently padded");
  for(int n=0;n<=table.Length;n++)Check(CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(table.Substring(0,n),isStreaming:true)!=null,"every table prefix renders");
 }
 static void AdvancedMathCases(){
  var brush=new Windows.UI.Xaml.Media.Brush();
  string matrix="\\begin{pmatrix}a & b \\\\ c & d\\end{pmatrix}";
  var layout=CX_RAI.Helpers.MathFormulaRenderer.Render(matrix,16,brush);
  var nodes=Elements(layout).ToList();
  Check(nodes.OfType<Windows.UI.Xaml.Controls.Grid>().Any(g=>g.RowDefinitions.Count==2&&g.ColumnDefinitions.Count==2&&g.Children.Count==4),"matrix gets bounded real row/column cells");
  string visible=string.Concat(nodes.OfType<Windows.UI.Xaml.Controls.TextBlock>().Select(t=>t.Text));
  Check(visible.Contains("a")&&visible.Contains("d")&&!visible.Contains("begin")&&visible.Contains("(")&&visible.Contains(")"),"pmatrix renders delimiters and all cells, not raw environment commands");
  string cases="f(x)=\\begin{cases}x^2 & x \\ge 0 \\\\ -x & x<0\\end{cases}";
  nodes=Elements(CX_RAI.Helpers.MathFormulaRenderer.Render(cases,16,brush)).ToList();
  Check(nodes.OfType<Windows.UI.Xaml.Controls.Grid>().Any(g=>g.RowDefinitions.Count==2&&g.ColumnDefinitions.Count==2),"cases aligns conditions in a second column");
  Check(nodes.OfType<Windows.UI.Xaml.Controls.TextBlock>().Any(t=>t.Text=="{"&&t.FontSize>20),"cases has a scaled left brace");
  string aligned="\\begin{aligned}a&=b+c\\\\d&=e\\end{aligned}";
  nodes=Elements(CX_RAI.Helpers.MathFormulaRenderer.Render(aligned,16,brush)).ToList();
  Check(nodes.OfType<Windows.UI.Xaml.Controls.Grid>().Any(g=>g.Children.Any(c=>c.HorizontalAlignment==Windows.UI.Xaml.HorizontalAlignment.Right)&&g.Children.Any(c=>c.HorizontalAlignment==Windows.UI.Xaml.HorizontalAlignment.Left)),"aligned equation columns preserve right/left alignment");
  foreach(string op in new[]{"sum","prod","int","iint","iiint","oint"}){
   string source="\\"+op+"\\limits_{i=0}^{n} x";
   nodes=Elements(CX_RAI.Helpers.MathFormulaRenderer.Render(source,16,brush)).ToList();
   Check(nodes.OfType<Windows.UI.Xaml.Controls.TextBlock>().Any(t=>t.FontSize>25),"large operator uses display-size glyph: "+op);
   Check(nodes.OfType<Windows.UI.Xaml.Controls.Grid>().Any(g=>g.RowDefinitions.Count==3&&g.Children.Count==3),"large operator has stacked upper and lower limits: "+op);
  }
  nodes=Elements(CX_RAI.Helpers.MathFormulaRenderer.Render("\\det(A)=ad-bc",16,brush)).ToList();
  Check(nodes.OfType<Windows.UI.Xaml.Controls.TextBlock>().Any(t=>t.Text=="det"&&t.FontStyle==Windows.UI.Text.FontStyle.Normal),"det operator uses upright Roman glyphs");
  foreach(string fallback in new[]{"\\frac{a}{b", "\\unknown{x}+1", "\\begin{unknown}a&b\\end{unknown}", "\\begin{pmatrix}a&b\\\\c&d"}){
   layout=CX_RAI.Helpers.MathFormulaRenderer.Render(fallback,16,brush);
   visible=string.Concat(Elements(layout).OfType<Windows.UI.Xaml.Controls.TextBlock>().Select(t=>t.Text));
   Check(visible==fallback,"unsupported/incomplete math retains exact source: "+fallback);
   Check(((CX_RAI.Helpers.MathFormulaRenderer.FormulaInfo)layout.Tag).Source==fallback,"fallback copy metadata preserves source");
  }
  string huge="\\frac{"+new string('x',17000)+"}{2}";
  Check(((Windows.UI.Xaml.Controls.TextBlock)CX_RAI.Helpers.MathFormulaRenderer.Render(huge,16,brush)).Text==huge,"oversized formula remains visible literal rather than allocating unbounded XAML");
  string atomBomb=string.Concat(Enumerable.Repeat("x^2+",2500));
  Check(((Windows.UI.Xaml.Controls.TextBlock)CX_RAI.Helpers.MathFormulaRenderer.Render(atomBomb,16,brush)).Text==atomBomb,"script-heavy formulas hit shared node budget instead of allocating thousands of XAML controls");
  string deep=string.Concat(Enumerable.Repeat("\\frac{",80))+"x"+string.Concat(Enumerable.Repeat("}{2}",80));
  Check(((Windows.UI.Xaml.Controls.TextBlock)CX_RAI.Helpers.MathFormulaRenderer.Render(deep,16,brush)).Text==deep,"deep recursion falls back to original source safely");
  string broken="$$\nx^2 + y^2\n## Later heading\n```csharp\nvar preserved = 1;\n```\n| A | B |\n|---|---|\n| one | two |\n$$z=2$$\nend";
  foreach(bool stream in new[]{false,true})foreach(bool compact in new[]{false,true}){
   var rendered=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(broken,normalizeCompactMarkdown:compact,isStreaming:stream);
   nodes=Elements(rendered).ToList();
   Check(nodes.OfType<Windows.UI.Xaml.Controls.RichTextBlock>().Any(t=>FlowText(t).Contains("Later heading")),"orphan delimiter cannot swallow later heading");
   Check(nodes.OfType<Windows.UI.Xaml.Controls.TextBlock>().Any(t=>InlineText(t.Inlines)=="var preserved = 1;"),"orphan delimiter cannot swallow later code block");
   Check(nodes.OfType<Windows.UI.Xaml.Controls.ScrollViewer>().Any(s=>s.Content is Windows.UI.Xaml.Controls.Grid),"orphan delimiter cannot swallow later table");
   Check(nodes.Any(n=>n.Tag is CX_RAI.Helpers.MathFormulaRenderer.FormulaInfo info&&info.Source=="z=2"),"later valid formula is not mispaired as orphan close");
  }
  string repeated="$$\n## Heading stays\n$$\n\\int_0^1 x\\,dx\n$$\n## Tail stays\n";
  foreach(bool stream in new[]{false,true}){
   nodes=Elements(CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(repeated,isStreaming:stream)).ToList();
   Check(nodes.OfType<Windows.UI.Xaml.Controls.RichTextBlock>().Any(t=>FlowText(t).Contains("Heading stays"))&&nodes.OfType<Windows.UI.Xaml.Controls.RichTextBlock>().Any(t=>FlowText(t).Contains("Tail stays")),"orphan $$ between real sections never flips following formula parsing state");
   Check(nodes.Any(n=>n.Tag is CX_RAI.Helpers.MathFormulaRenderer.FormulaInfo info&&info.Source.Contains("\\int_0^1")),"formula after orphan close still renders independently");
  }
  string bareMath="\\int_0^1 x^2\\,dx\n=\\left[\\frac{x^3}{3}\\right]_0^1\n=\\frac{1}{3}\n\n### 矩阵\nA=\n\\begin{pmatrix}1 & 2\\\\3 & 4\\end{pmatrix},\n\\qquad\n\\det(A)=1\\cdot4-2\\cdot3=-2\n\n### 分段函数\n|x|=\n\\begin{cases}x, & x\\ge 0\\\\-x, & x<0\\end{cases}\n\n## 1. 文本样例\n普通文字仍然按 Markdown 显示。\n\n### 列表与任务框\n1. 检查标题字号。\n- [x] 已提供测试内容\n\n```python\ndef square(n):\n    return sum(x * x for x in range(1, n + 1))\n```";
  foreach(bool compact in new[]{false,true}){
   var bare=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(bareMath,normalizeCompactMarkdown:compact,isStreaming:false);
   var bareNodes=Elements(bare).ToList();
   var formulas=bareNodes.Where(n=>n.Tag is CX_RAI.Helpers.MathFormulaRenderer.FormulaInfo).ToList();
   if(formulas.Count!=3) Console.Error.WriteLine("Bare formula count="+formulas.Count+" compact="+compact+" sources="+string.Join(" || ",formulas.Select(n=>((CX_RAI.Helpers.MathFormulaRenderer.FormulaInfo)n.Tag).Source)));
   Check(formulas.Count==3,"bare integral, matrix and cases display math render without dollar fences");
   Check(((CX_RAI.Helpers.MathFormulaRenderer.FormulaInfo)formulas[0].Tag).Source.Contains("\\frac{1}{3}"),"bare multiline integral derivation remains one equation block");
   Check(((CX_RAI.Helpers.MathFormulaRenderer.FormulaInfo)formulas[1].Tag).Source.Contains("\\det(A)"),"matrix and determinant align within one display block");
   Check(((CX_RAI.Helpers.MathFormulaRenderer.FormulaInfo)formulas[2].Tag).Source.Contains("\\begin{cases}"),"bare piecewise expression renders as math");
   Check(bareNodes.OfType<Windows.UI.Xaml.Controls.RichTextBlock>().Any(t=>FlowText(t).Contains("1. 文本样例"))&&bareNodes.OfType<Windows.UI.Xaml.Controls.RichTextBlock>().Any(t=>FlowText(t).Contains("列表与任务框")),"headings after un-delimited math remain Markdown");
   Check(bareNodes.OfType<Windows.UI.Xaml.Controls.TextBlock>().Any(t=>InlineText(t.Inlines).Contains("return sum(x * x")),"code after un-delimited math remains a code block");
  }
  foreach(string body in new[]{matrix,cases,aligned,"\\int_0^1 x^2\\,dx"}){
   string markdown="before\n$$\n"+body+"\n$$\nafter";
   var result=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(markdown);
   Check(result.Children.Count==3,"advanced math keeps surrounding prose flows");
   var copy=Elements(result).OfType<Windows.UI.Xaml.Controls.Button>().Single();copy.Invoke();
   Check(Windows.ApplicationModel.DataTransfer.Clipboard.Text==body,"advanced math copies exact LaTeX source");
   foreach(int length in Enumerable.Range(1,markdown.Length))Check(CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(markdown.Substring(0,length),isStreaming:true)!=null,"advanced formula streaming prefixes render");
  }
 }
 static void MermaidCases(){
  const string pie="pie showData\n title Cache\n \"Hit\" : 95\n \"Miss\" : 5";
  foreach(bool compact in new[]{false,true})foreach(string close in new[]{"```","``",""}){
   CX_RAI.Helpers.MermaidRenderer.Calls.Clear();
   string input="before\n```mermaid\n"+pie+(close.Length==0?"":"\n"+close+"\n\n**after**");
   var result=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(input,normalizeCompactMarkdown:compact);
   Check(CX_RAI.Helpers.MermaidRenderer.Calls.SequenceEqual(new[]{pie}),"completed Mermaid normal/short/EOF fence must dispatch exactly one clean diagram");
   if(close.Length>0)Check(Elements(result).OfType<Windows.UI.Xaml.Controls.RichTextBlock>().Any(t=>FlowText(t).Contains("after")),"prose after a short Mermaid fence must resume Markdown");
   CX_RAI.Helpers.MermaidRenderer.Calls.Clear();
   CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(input,normalizeCompactMarkdown:compact,isStreaming:true);
   Check(CX_RAI.Helpers.MermaidRenderer.Calls.Count==0,"streaming diagram must stay source without opening renderers");
  }
  CX_RAI.Helpers.MermaidRenderer.Calls.Clear();
  var literal=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("```python\nprint(1)\n``\nprint(2)\n```");
  Check(CX_RAI.Helpers.MermaidRenderer.Calls.Count==0&&Elements(literal).OfType<Windows.UI.Xaml.Controls.TextBlock>().Any(t=>InlineText(t.Inlines).Contains("``\nprint(2)")),"short-close recovery must not change ordinary code");
  CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("```mermaid\n"+new string('x',60001)+"\n```");
  Check(CX_RAI.Helpers.MermaidRenderer.Calls.Count==0,"oversized Mermaid source must remain bounded literal");
 }
 static void RecoveredTableCases(){
  var samples=new[]{"| 证书 | 成本 | 周期 | 适合 |\n---|---|---|\n AWS Cloud Practitioner | ~$100 USD | 2-4 周 | 云基础入门 |", "| 形态 | 上下文关系 | 典型实现 | ---|---| 同时与两个 agent 对话 | 完全独立 | 两个 chat | 多 agent 系统 | 调度层中转 | Planner → Coder |", "| 类型 | 命中条件 | 多 agent 的影响 | ---|---| Prompt Cache | 前缀完全一致 | 各自独立 | KV Cache | 序列前缀一致 | 内存翻倍 |"};
  foreach(bool compact in new[]{false,true})foreach(bool live in new[]{false,true})foreach(string sample in samples){
   var result=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(sample,normalizeCompactMarkdown:compact,isStreaming:live);
   var tables=result.Children.OfType<Windows.UI.Xaml.Controls.ScrollViewer>().ToList();
   Check(tables.Count==1,"each actual malformed DeepSeek sample becomes one table in live and final rendering");
   var grid=(Windows.UI.Xaml.Controls.Grid)tables[0].Content;
   Check(grid.ColumnDefinitions.Count==(sample.Contains("证书")?4:3),"missing separator cell cannot drop a header column");
  }
  foreach(string text in new[]{"a | b | prose", "`| A | B | C | ---|---| x | y | z |`", "```text\n| A | B | C | ---|---| x | y | z |\n```", "A \\| B \\| C --- text"})
   Check(!CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(text).Children.OfType<Windows.UI.Xaml.Controls.ScrollViewer>().Any(),"prose, escaped pipes and code must remain literal");
  string escaped="| A | B | C | ---|---| a\\|b | `x|y` | z |";
  var nodes=Elements(CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(escaped)).OfType<Windows.UI.Xaml.Controls.TextBlock>().Select(t=>InlineText(t.Inlines)).ToList();
  Check(nodes.Contains("a|b")&&nodes.Contains("x|y"),"table recovery preserves escaped and code pipes as cell text");
  string missingCells="| 项目 | 参考价 | 说明 |\n|---|---|\n| 主机 | 180 | 二手 |\n| 显示器 | 80 |\n键鼠 | 30 |\n| **合计** | 290 | 保留备注 |\n正文有 | 符号，不算表格。";
  foreach(bool compact in new[]{false,true})foreach(bool live in new[]{false,true}){
   var result=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown(missingCells,normalizeCompactMarkdown:compact,isStreaming:live);
   var viewport=result.Children.OfType<Windows.UI.Xaml.Controls.ScrollViewer>().Single();
   var grid=(Windows.UI.Xaml.Controls.Grid)viewport.Content;
   var text=grid.Children.Cast<Windows.UI.Xaml.Controls.Border>().Select(cell=>InlineText(((Windows.UI.Xaml.Controls.TextBlock)cell.Child).Inlines)).ToArray();
   Check(text.Length==15&&text[6]=="显示器"&&text[8]==""&&text[9]=="键鼠"&&text[11]==""&&text[12]=="合计"&&text[14]=="保留备注","short rows pad the missing cell while preserving the later complete row and inline formatting");
   Check(result.Children.OfType<Windows.UI.Xaml.Controls.RichTextBlock>().Any(flow=>FlowText(flow).Contains("正文有 | 符号，不算表格。")),"ordinary prose with a pipe is not consumed as a short table row");
   foreach(double width in new[]{360d,480d,980d,260d,360d}){
    viewport.Resize(width);
    Check(Math.Abs(grid.ColumnDefinitions.Sum(column=>column.Width.Value)+2-Math.Max(width,302))<0.001,"all three columns fit their extent after narrowing and widening");
    Check(viewport.HorizontalScrollMode==(width<302?Windows.UI.Xaml.Controls.ScrollMode.Enabled:Windows.UI.Xaml.Controls.ScrollMode.Disabled),"only genuine table overflow enables horizontal scrolling");
   }
  }
 }
 static void Mdl2AppearanceCases(){
  CX_RAI.Services.UiStyleService.IsMdl2=true;
  RenderCases();MathAndStreamCases();AdvancedMathCases();MermaidCases();
  var code=CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("```csharp\nint count = 1;\n```");
  var surface=(Windows.UI.Xaml.Controls.Border)code.Children[0];
  Check(ReferenceEquals(surface.Background,Windows.UI.Xaml.Application.Current.Resources["SystemControlBackgroundBaseLowBrush"]),"MDL2 code surface uses the system background");
  var nodes=Elements(code).ToList();
  Check(nodes.OfType<Windows.UI.Xaml.Controls.Button>().All(b=>b.ClearedValues==4&&double.IsNaN(b.Height)&&b.MinHeight==32),"MDL2 code commands restore native style, backgrounds, foregrounds and borders");
  Check(nodes.OfType<Windows.UI.Xaml.Controls.TextBlock>().Any(t=>ReferenceEquals(t.Foreground,Windows.UI.Xaml.Application.Current.Resources["SystemControlForegroundBaseHighBrush"])&&InlineText(t.Inlines)=="int count = 1;"),"MDL2 code inherits semantic text color without dark-only syntax colors");
  var flow=(Windows.UI.Xaml.Controls.RichTextBlock)CX_RAI.Helpers.MarkdownHelper.RenderMarkdown("plain `inline`").Children[0];
  Check(((Windows.UI.Xaml.Documents.Paragraph)flow.Blocks[0]).Inlines.OfType<Windows.UI.Xaml.Documents.Run>().All(run=>run.Foreground==null),"MDL2 inline code inherits the owner's live foreground");
  CX_RAI.Services.UiStyleService.IsMdl2=false;
 }
 static int Main(){try{RenderCases();MathAndStreamCases();AdvancedMathCases();MermaidCases();RecoveredTableCases();Mdl2AppearanceCases();Console.WriteLine("PASS: "+checks+" production Markdown/math/stream rendering assertions across Current and MDL2");return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
