param([string]$OutputDirectory = '', [string]$QaVersion = '0.0.8.0', [switch]$PointerOnly,
    [switch]$ComposerAndTableOnly,
    [ValidateSet('current','mdl2')][string]$UiStyle = 'current',
    [string]$QaIdentity = 'CXRAI.ChatRich.QA1830')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts/chat-rich-native-20261028' }
$out = [IO.Path]::GetFullPath($OutputDirectory)
[void][IO.Directory]::CreateDirectory($out)
[void][IO.Directory]::CreateDirectory((Join-Path $out 'Assets'))
$utf8 = [Text.UTF8Encoding]::new($false)
function Write-Source([string]$name, [string]$text) {
    if ($PointerOnly) { $text = $text.Replace('const bool ManualPointerMode = false;', 'const bool ManualPointerMode = true;') }
    if ($ComposerAndTableOnly) { $text = $text.Replace('const bool ComposerAndTableMode = false;', 'const bool ComposerAndTableMode = true;') }
    [IO.File]::WriteAllText((Join-Path $out $name), $text, $utf8)
}

$view = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
$appearance = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.Appearance.cs'))
$appearanceStart = $appearance.IndexOf('        private ListView _mdl2SkillList;')
$appearanceMethods = $appearance.Substring($appearanceStart, $appearance.LastIndexOf('    }') - $appearanceStart)
$composerMenus = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.ComposerMenus.cs'))
$composerStart = $composerMenus.IndexOf('        private Flyout _composerAttachFlyout;')
if ($composerStart -lt 0) { throw 'Production composer Flyout entry point moved' }
$composerMethods = $composerMenus.Substring($composerStart, $composerMenus.LastIndexOf('    }') - $composerStart)
function Extract-Method([string]$first, [string]$next) {
    $start = $view.IndexOf('        private ' + $first)
    $end = $view.IndexOf('        private ' + $next, $start + 1)
    if ($start -lt 0 -or $end -le $start) { throw "Production method moved: $first" }
    $view.Substring($start, $end - $start)
}
$methods = (Extract-Method 'void UpdatePreviewLayout(' 'static void ApplyPreviewLayout(') +
    (Extract-Method 'static void ApplyPreviewLayout(' 'void UpdateModelSelectorPresentation(') +
    (Extract-Method 'void UpdateModelSelectorPresentation(' 'void UpdateComposerPlaceholder(') +
    (Extract-Method 'void UpdateComposerPlaceholder(' 'static string GetModelDisplayName(') +
    (Extract-Method 'void PositionSkillSuggestions(' 'void CloseSkillSuggestions(') +
    (Extract-Method 'void UpdateDesktopMenuBounds(' 'static TextBlock CreateDesktopMenuHeader(') +
    (Extract-Method 'static TextBlock CreateDesktopMenuHeader(' 'Button CreateDesktopMenuButton(') +
    (Extract-Method 'Button CreateDesktopMenuButton(' 'FrameworkElement CreateDesktopSkillMenu(') +
    (Extract-Method 'void SetDesktopMenuSelected(Button button, bool selected)' 'void SetDesktopMenuSelected(Button button, string text, bool selected)') +
    (Extract-Method 'void SetDesktopMenuSelected(Button button, string text, bool selected)' 'void UpdateDesktopModelMenuSelection(') +
    (Extract-Method 'void CloseAttachMenu(' 'void AttachMenuItem_Click(') +
    (Extract-Method 'void AttachFlyout_Opened(' 'static Control FindFlyoutPresenter(') +
    (Extract-Method 'static Control FindFlyoutPresenter(' 'bool _syncingAttachMenuToggles;')

$x = [Xml.XmlDocument]::new()
$x.Load((Join-Path $root 'CX RAI/Views/ChatPage.xaml'))
$ns = [Xml.XmlNamespaceManager]::new($x.NameTable)
$ns.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
$composer = $x.SelectSingleNode('//*[@x:Name="ComposerInputGrid"]', $ns).ParentNode.ParentNode.CloneNode($true)
$composerDivider = $x.SelectSingleNode('//*[@x:Name="ComposerDivider"]', $ns).CloneNode($true)
$turnNavigation = $x.SelectSingleNode('//*[@x:Name="ChatIndexNavigator"]', $ns).CloneNode($true)
$closeOverview = $x.SelectSingleNode('//*[@x:Name="CloseConversationOverviewButton"]', $ns).CloneNode($true)
$closeOverview.RemoveAttribute('Click')
$attach = $composer.SelectSingleNode('.//*[@x:Name="AttachButton"]', $ns)
$attach.SetAttribute('Click', 'Attach_Click')
$skillSurface = $x.SelectSingleNode('//*[@x:Name="SkillSuggestionSurface"]', $ns).CloneNode($true)
$copyOverlay = $x.SelectSingleNode('//*[@x:Name="ConversationCopyOverlay"]', $ns).CloneNode($true)
$main = [Xml.XmlDocument]::new()
$main.Load((Join-Path $root 'CX RAI/Views/MainPage.xaml'))
$sidebar = $main.SelectSingleNode('//*[@x:Name="SidebarPanel"]', $ns).CloneNode($true)
$sidebar.SetAttribute('Grid.Row', '0')
$sidebar.SetAttribute('Grid.Column', '0')
$sidebar.SetAttribute('Grid.ColumnSpan', '2')
$sidebar.SetAttribute('Visibility', 'Visible')
$sidebar.SetAttribute('Width', '280')
$sidebar.SelectSingleNode('*[local-name()="Grid.RenderTransform"]').RemoveAll()
$sidebar.RemoveChild($sidebar.SelectSingleNode('*[local-name()="Grid.RenderTransform"]')) | Out-Null
$backdrop = $sidebar.SelectSingleNode('.//*[@x:Name="SidebarOverlayBackdrop"]', $ns)
$backdrop.SetAttribute('Visibility', 'Visible')
$resourceDictionary = $main.DocumentElement.SelectSingleNode('*[local-name()="Page.Resources"]/*[local-name()="ResourceDictionary"]').CloneNode($true)
foreach ($style in $x.DocumentElement.SelectNodes('*[local-name()="Page.Resources"]/*')) {
    if ($style.LocalName -eq 'Style') { [void]$resourceDictionary.AppendChild($main.ImportNode($style, $true)) }
}
$resources = $resourceDictionary.OuterXml
$events = @('Click','Opened','Closed','SelectionChanged','TextChanged','DragOver','Drop','Paste','Toggled','QuerySubmitted','TextChanging','PointerPressed','PointerEntered','PointerExited','SizeChanged','Loaded','Unloaded','ItemClick','KeyDown','RightTapped','ContainerContentChanging')
foreach ($node in @($resourceDictionary.SelectNodes('descendant-or-self::*')) + @($composer.SelectNodes('descendant-or-self::*')) + @($composerDivider.SelectNodes('descendant-or-self::*')) + @($turnNavigation.SelectNodes('descendant-or-self::*')) + @($sidebar.SelectNodes('descendant-or-self::*')) + @($skillSurface.SelectNodes('descendant-or-self::*')) + @($copyOverlay.SelectNodes('descendant-or-self::*'))) {
    foreach ($event in $events) { $node.RemoveAttribute($event) }
}
$resources = $resourceDictionary.OuterXml
$page = @"
<Page x:Class="ChatRichQA.HarnessPage"
 xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
 xmlns:controls="using:CX_RAI.Controls" xmlns:helpers="using:CX_RAI.Helpers"
 Background="{ThemeResource ApplicationPageBackgroundThemeBrush}">
 <Page.Resources>$resources</Page.Resources>
 <Grid>
  <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
  <StackPanel Orientation="Horizontal" Padding="8">
   <Button Content="Phone 360" Click="Phone_Click"/>
   <Button Content="Desktop" Click="Desktop_Click" Margin="4,0"/>
   <Button Content="Skills" Click="Skills_Click"/>
   <Button Content="Sidebar" Click="Sidebar_Click" Margin="4,0"/>
   <Button Content="Stream" Click="Stream_Click"/>
   <Button Content="Snapshot" Click="Snapshot_Click" Margin="4,0"/>
   <Button Content="Inspect selection" Click="Inspect_Click"/>
   <Button Content="Copy view" Click="CopyConversation_Click"/>
   <Button Content="Attach menu" Click="Attach_Click"/>
  </StackPanel>
  <Grid x:Name="TestSurface" Grid.Row="1" HorizontalAlignment="Left" Width="1120">
   <Grid.ColumnDefinitions><ColumnDefinition Width="0"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
   <Grid x:Name="QAChatLayoutRoot" Grid.Column="1" Background="{ThemeResource ApplicationPageBackgroundThemeBrush}">
    <Grid.RowDefinitions><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
    <Grid x:Name="MessageArea">
     <Border x:Name="ModeSwitchHint" Visibility="Collapsed"/>
     <ScrollViewer x:Name="MessageScrollViewer" VerticalScrollBarVisibility="Auto">
      <helpers:MessageSelectionHost x:Name="ConversationSelection"><StackPanel x:Name="MessagePanel" Margin="12"/></helpers:MessageSelectionHost>
     </ScrollViewer>
     $($turnNavigation.OuterXml)
     $($closeOverview.OuterXml)
    </Grid>
    $($composerDivider.OuterXml)
    $($composer.OuterXml)
    $($skillSurface.OuterXml)
    $($copyOverlay.OuterXml)
   </Grid>
   $($sidebar.OuterXml)
  </Grid>
  <TextBlock x:Name="Status" Grid.Row="2" TextWrapping="Wrap" MaxLines="2" MaxHeight="42" Margin="8"/>
 </Grid>
</Page>
"@
Write-Source 'HarnessPage.xaml' $page

Write-Source 'HarnessPage.xaml.cs' (@'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using Windows.ApplicationModel.ExtendedExecution;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using CX_RAI.Helpers;
using CX_RAI.Models;
using CX_RAI.Services;
namespace ChatRichQA {
 public sealed partial class HarnessPage : Page {
  const bool ManualPointerMode = false;
  const bool ComposerAndTableMode = false;
  public new double ActualWidth => TestSurface.Width;
  bool IsMobileDevice;
  bool CanUseChatFlow => false;
  bool _chatFlowEnabled;
  void ToggleChatFlow(){}
  void OpenWebChatFlow(){}
  bool _isNavigatedAway;
  bool _isSending, _isStreaming, _workingDirectoryEnabled;
  readonly List<string> _selectedSkills=new List<string>();
  bool IsDesktopDevice => !IsMobileDevice;
  Flyout _skillSuggestionFlyout;bool skillOpen;
  readonly Dictionary<Button,TextBlock> _desktopMenuLabels=new Dictionary<Button,TextBlock>();
  readonly Dictionary<Button,FontIcon> _desktopMenuChecks=new Dictionary<Button,FontIcon>();
  string _selectedModel="auto", _selectedModelDisplayName="Smart model with a longer name";
  bool streaming;
  readonly System.Threading.SemaphoreSlim inputLogGate=new System.Threading.SemaphoreSlim(1,1);
  int offset;
  DispatcherTimer timer;
  Border live;
  StackPanel _desktopSkillListPanel;
  TextBox _mdl2NativeReference;
  bool _composerRealFocusVerified;
  ScrollViewer _nativeWheelTable;
  bool _nativeWheelDown,_nativeWheelUp;
  readonly System.Threading.SemaphoreSlim _nativeWheelLogGate=new System.Threading.SemaphoreSlim(1,1);
  string sample = "# Streaming Markdown\n**Bold** and *italic*; inline $x^2 + \\frac{1}{2}$\n\n| Item | Value |\n|---|---|\n| alpha | 123 |\n| beta | 456 |\n\n$$\\frac{-b+\\sqrt{b^2-4ac}}{2a}$$\n\nAfter the table and formula.";
  public HarnessPage() {
   InitializeComponent();
   ConfigureMdl2Presentation();
   Resources["ComposerMenuItemCornerRadius"]=new CornerRadius(UiStyleService.IsMdl2?0:DeviceCompatibilityService.IsWindows11?8:0);
   Background=new SolidColorBrush(Colors.Transparent);
   _skillSuggestionFlyout=new Flyout{Placement=ApiInformation.IsEnumNamedValuePresent("Windows.UI.Xaml.Controls.Primitives.FlyoutPlacementMode","TopEdgeAlignedLeft")?FlyoutPlacementMode.TopEdgeAlignedLeft:FlyoutPlacementMode.Top};
   if(UiStyleService.IsMdl2)_skillSuggestionFlyout.FlyoutPresenterStyle=Resources["Mdl2SkillSuggestionPresenterStyle"] as Style;
   QAChatLayoutRoot.Children.Remove(SkillSuggestionSurface);
   SkillSuggestionSurface.Margin=new Thickness(0);SkillSuggestionSurface.HorizontalAlignment=HorizontalAlignment.Stretch;SkillSuggestionSurface.VerticalAlignment=VerticalAlignment.Stretch;
   UpdateSkillSuggestionFrame(true);_skillSuggestionFlyout.Content=SkillSuggestionSurface;
   _skillSuggestionFlyout.Opened+=AttachFlyout_Opened;
   _skillSuggestionFlyout.Closed+=(s,e)=>{skillOpen=false;SkillSuggestionSurface.Visibility=Visibility.Collapsed;};
   Windows11VisualStyleService.StyleMenuFlyout(AttachFlyout);
   ConfigureComposerMenus();
   AttachFlyout.Opened+=(s,e)=>Windows11VisualStyleService.StyleMenuFlyout(AttachFlyout);
   SkillsMenuItem.Click+=Skills_Click;
   foreach(var item in ModelSelectorFlyout.Items.OfType<MenuFlyoutItem>())item.Click+=ModelItem_Click;
   CloseCopyButton().Click+=CloseConversationCopy_Click;
   MessageArea.SizeChanged+=(s,e)=>{if(SkillSuggestionSurface.Visibility==Visibility.Visible)PositionSkillSuggestions();};
   SidebarPanel.Visibility=Visibility.Collapsed;
   PinnedSectionHeader.Visibility=Visibility.Visible;
   FolderSectionCountText.Text="1";PinnedSessionCountText.Text="3";UncategorizedSessionCountText.Text="20";
   NewFolderButton.Visibility=Visibility.Collapsed;
   CustomLocalSectionHeaderButton.Visibility=Visibility.Visible;CustomLocalSessionCountText.Text="12";
   if(ManualPointerMode){
    ConversationSelection.AddHandler(UIElement.PointerPressedEvent,new Windows.UI.Xaml.Input.PointerEventHandler((s,e)=>InputTrace("routed-press",e)),true);
    ConversationSelection.AddHandler(UIElement.PointerMovedEvent,new Windows.UI.Xaml.Input.PointerEventHandler((s,e)=>{if(e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)InputTrace("routed-move",e);}),true);
    ConversationSelection.AddHandler(UIElement.PointerReleasedEvent,new Windows.UI.Xaml.Input.PointerEventHandler(async(s,e)=>{InputTrace("routed-release",e);await PersistInput();}),true);
    Window.Current.CoreWindow.PointerPressed+=(s,e)=>CX_RAI.Services.DiagnosticLog.Record("core-press:"+e.CurrentPoint.Position);
    Window.Current.CoreWindow.PointerMoved+=(s,e)=>{if(e.CurrentPoint.Properties.IsLeftButtonPressed)CX_RAI.Services.DiagnosticLog.Record("core-move:"+e.CurrentPoint.Position);};
    Window.Current.CoreWindow.PointerReleased+=async(s,e)=>{CX_RAI.Services.DiagnosticLog.Record("core-release:"+e.CurrentPoint.Position);await PersistInput();};
   }
   Loaded+=async(s,e)=>{
    try{
     if(ManualPointerMode){Setup();Desktop_Click(null,null);await Snapshot("pointer-ready");await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("pointer-ready.txt",CreationCollisionOption.ReplaceExisting),"Real input required; no reflected selection range is applied.");return;}
     Setup();Desktop_Click(null,null);
     if(ComposerAndTableMode){await ComposerAndTableCases();return;}
     await ComposerVisualStateCases();await Mdl2ComposerButtonCases();await Mdl2UserMessageThemeCases();await Mdl2DynamicThemeCases();await Snapshot("desktop");Skills_Click(null,null);await Snapshot("desktop-skills");Skills_Click(null,null);await AttachCase("desktop-attach");await ModelCase();Phone_Click(null,null);await Snapshot("phone");Skills_Click(null,null);await Snapshot("phone-skills");Skills_Click(null,null);await AttachCase("phone-attach");
     Sidebar_Click(null,null);await Snapshot("sidebar-folded");NewFolderButton.Visibility=Visibility.Visible;await Snapshot("sidebar-expanded");await HeaderCases();Sidebar_Click(null,null);
     await NativeSelectionCases();await StreamCases();await CopySnapshotCases();await NativeTableWheelCases();
     await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("qa-complete.txt",CreationCollisionOption.ReplaceExisting),"PASS offline native QA; physical WP10 and real pointer drag remain separate acceptance checks.");
    }catch(Exception error){await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("qa-failure.txt",CreationCollisionOption.ReplaceExisting),error.ToString());}
   };
  }
  async Task ComposerAndTableCases(){
   await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("qa-scope.txt",CreationCollisionOption.ReplaceExisting),"Targeted composer/template/button and table-layout scope only. Menu, selection, image and general UI cases are excluded; previous full-scope failures remain separate evidence. Actual wheel acceptance requires native-table-wheel-result.txt.");
   using(var lease=new ExtendedExecutionSession{Reason=ExtendedExecutionReason.Unspecified,Description="Finish finite offline native composer and table assertions"}){
    var allowed=await lease.RequestExtensionAsync();await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("qa-execution-lease.txt",CreationCollisionOption.ReplaceExisting),allowed.ToString()+"; lease covers only finite automatic cases, not external input acceptance.");
    var failures=new List<string>();
    try{await ComposerBoundsCases();}catch(Exception error){failures.Add("ComposerBoundsCases: "+error);}
    try{await ComposerVisualStateCases();}catch(Exception error){failures.Add("ComposerVisualStateCases: "+error);}
    try{await Mdl2ComposerButtonCases();}catch(Exception error){failures.Add("Mdl2ComposerButtonCases: "+error);}
    try{await NativeTableWheelCases();}catch(Exception error){failures.Add("NativeTableWheelCases: "+error);}
    string name=failures.Count==0?"qa-complete.txt":"qa-failure.txt";
    string result=failures.Count==0?"PASS targeted aligned native composer/template/button and table layout/programmatic-scroll assertions only. Native real-focus comparison="+(_composerRealFocusVerified?"PASS":"INCONCLUSIVE; see composer-real-focus.txt")+". Actual wheel still requires native-table-wheel-result.txt; no menu or general-suite pass is claimed.":string.Join("\n\n",failures);
    await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync(name,CreationCollisionOption.ReplaceExisting),result);
   }
  }
  Rect Bounds(FrameworkElement element) => element.TransformToVisual(TestSurface).TransformBounds(new Rect(0,0,element.ActualWidth,element.ActualHeight));
  async Task ComposerBoundsCases(){
   var report=new StringBuilder();
   try{
    foreach(double width in new[]{360d,480d,Math.Min(1120,Window.Current.Bounds.Width)}){
     TestSurface.Width=width;
     UpdatePreviewLayout();await Task.Delay(60);UpdateLayout();
     foreach(string state in new[]{"Normal","PointerOver"}){
      foreach(Button command in new[]{AttachButton,VoiceInputButton,SendButton})VisualStateManager.GoToState(command,state,false);
      UpdateLayout();
      var first=Bounds(VoiceInputButton);var editor=Bounds(InputTextBox);
      if(Bounds(AttachButton).Right>editor.Left+0.5||Bounds(VoiceInputButton).Right>Bounds(SendButton).Left+0.5||
         ComposerActions.Children.Count!=2||editor.Right-(UiStyleService.IsMdl2?0:InputTextBox.Padding.Right)>first.Left+0.5)
       throw new Exception("Composer controls share a hit area at width="+width+" state="+state);
      report.AppendLine("PASS width="+width+" state="+state+" editor="+editor+" first right action="+first);
     }
    }
    Windows11VisualStyleService.StyleRoundedControl(InputTextBox);
    var border=Descendants(InputTextBox).OfType<Border>().FirstOrDefault(part=>part.Name=="BorderElement");
    if(border==null||!border.CornerRadius.Equals(new CornerRadius(0))||
       (Windows11VisualStyleService.IsSupported&&!InputTextBox.CornerRadius.Equals(new CornerRadius(0)))||!ComposerInputSurface.CornerRadius.Equals(new CornerRadius(0)))
     throw new Exception("The native composer stopped being square");
    await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("composer-native-bounds.txt",CreationCollisionOption.ReplaceExisting),report.ToString()+"PASS square native input and composer surface");
   }finally{Desktop_Click(null,null);}
  }
  void InputTrace(string name,Windows.UI.Xaml.Input.PointerRoutedEventArgs e){var flags=BindingFlags.Instance|BindingFlags.NonPublic;CX_RAI.Services.DiagnosticLog.Record(name+" source="+e.OriginalSource?.GetType().Name+" point="+e.GetCurrentPoint(ConversationSelection).Position+" dragging="+typeof(MessageSelectionHost).GetField("dragging",flags).GetValue(ConversationSelection)+" coordinated="+typeof(MessageSelectionHost).GetField("coordinated",flags).GetValue(ConversationSelection));}
  async Task PersistInput(){await inputLogGate.WaitAsync();try{await Task.Delay(20);string text;try{text=ConversationSelection.SelectedText??"(no coordinated selection)";}catch(Exception error){text="SELECTION READ FAILED: "+error;}await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("pointer-events.txt",CreationCollisionOption.ReplaceExisting),CX_RAI.Services.DiagnosticLog.Events);await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("pointer-selected.txt",CreationCollisionOption.ReplaceExisting),text);if(ConversationSelection.HasSelection)await Snapshot("pointer-selection");}catch(Exception error){CX_RAI.Services.DiagnosticLog.Record("log-failed:"+error);}finally{inputLogGate.Release();}}
  void Setup(){
   UpdatePreviewLayout();UpdateModelSelectorPresentation();
   AddMessage("User: copy from the middle of this first message.",true);
   AddMessage("# Assistant heading\nAlpha **bold** and [link](https://example.com).\n\n| Header A | Header B |\n|---|---|\n| first cell | second cell |\n| third cell | fourth cell |\n\nAfter table.",false);
   AddMessage("Next user message ends here.",true);
   AddMessage("$$\\frac{-b+\\sqrt{b^2-4ac}}{2a}$$\nInline: $x^2 + \\alpha \\leq \\infty$",false);
   Status.Text="OFFLINE QA. Actual production helpers and extracted layout. No account, network capability or product data.";
  }
  Button CloseCopyButton(){return Descendants(ConversationCopyOverlay).OfType<Button>().First();}
  static IEnumerable<DependencyObject> Descendants(DependencyObject node){for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){var child=VisualTreeHelper.GetChild(node,i);yield return child;foreach(var descendant in Descendants(child))yield return descendant;}}
  static double LinearChannel(double value){value/=255;return value<=0.04045?value/12.92:Math.Pow((value+0.055)/1.055,2.4);}
  static double Luminance(Color value){return 0.2126*LinearChannel(value.R)+0.7152*LinearChannel(value.G)+0.0722*LinearChannel(value.B);}
  static double BrushContrast(SolidColorBrush brush,Color background,double opacity=1){double alpha=brush.Color.A/255d*brush.Opacity*opacity;var color=Color.FromArgb(255,(byte)(brush.Color.R*alpha+background.R*(1-alpha)),(byte)(brush.Color.G*alpha+background.G*(1-alpha)),(byte)(brush.Color.B*alpha+background.B*(1-alpha)));double a=Luminance(color),b=Luminance(background);return (Math.Max(a,b)+0.05)/(Math.Min(a,b)+0.05);}
  static Brush PlaceholderBrush(FrameworkElement placeholder){return placeholder is TextBlock text?text.Foreground:(placeholder as Control)?.Foreground;}
  static double TemplateOpacity(FrameworkElement part,FrameworkElement owner){double value=1;for(DependencyObject node=part;node!=null&&node!=owner;node=VisualTreeHelper.GetParent(node))if(node is FrameworkElement element)value*=element.Opacity;return value;}
  static bool TransparentBrush(Brush brush){return brush==null||(brush is SolidColorBrush solid&&solid.Color.A*solid.Opacity==0);}
  static bool SameRgb(SolidColorBrush left,SolidColorBrush right){return left!=null&&right!=null&&left.Color.R==right.Color.R&&left.Color.G==right.Color.G&&left.Color.B==right.Color.B;}
  static string NativeStateSummary(Control control){
   var report=new StringBuilder("focus="+control.FocusState+" requested="+control.RequestedTheme+" actual="+control.ActualTheme+" size="+control.ActualWidth+"x"+control.ActualHeight);
   if(VisualTreeHelper.GetChildrenCount(control)>0&&VisualTreeHelper.GetChild(control,0) is FrameworkElement root)foreach(var group in VisualStateManager.GetVisualStateGroups(root)){
    report.Append(" group="+group.Name+":"+group.CurrentState?.Name);
    foreach(var state in group.States.Where(item=>item.Name=="Focused"))if(state.Storyboard!=null)foreach(var timeline in state.Storyboard.Children)report.Append(" focusedTarget="+Storyboard.GetTargetName(timeline)+"."+Storyboard.GetTargetProperty(timeline));
   }
   return report.ToString();
  }
  static string NativeCommonState(Control control){
   if(VisualTreeHelper.GetChildrenCount(control)>0&&VisualTreeHelper.GetChild(control,0) is FrameworkElement root)foreach(var group in VisualStateManager.GetVisualStateGroups(root))if(group.Name=="CommonStates")return group.CurrentState?.Name;
   return null;
  }
  sealed class NativeFocusObservation{public string State,Border,Detail;public Thickness Thickness;public FocusState Focus;public bool Requested;}
  async Task<NativeFocusObservation> ObserveRealEditorFocus(TextBox editor){
   editor.IsEnabled=false;await Task.Delay(40);editor.IsEnabled=true;editor.Text="Native focus 123";await Task.Delay(60);UpdateLayout();
   bool requested=editor.Focus(FocusState.Programmatic);editor.Select(2,5);await Task.Delay(60);UpdateLayout();
   var border=Descendants(editor).OfType<Border>().FirstOrDefault(element=>element.Name=="BorderElement");if(border==null)throw new Exception("Real-focus observation lost the native editor border");
   return new NativeFocusObservation{State=NativeCommonState(editor),Border=BrushSignature(border.BorderBrush),Thickness=border.BorderThickness,Focus=editor.FocusState,Requested=requested,Detail=NativeStateSummary(editor)};
  }
  async Task<bool> ComposerRealFocusCases(StringBuilder observations){
   var report=new StringBuilder();bool allFocused=true;bool highContrast=new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
   foreach(var theme in highContrast?new[]{InputTextBox.RequestedTheme}:new[]{ElementTheme.Dark,ElementTheme.Light,ElementTheme.Dark}){
    TestSurface.RequestedTheme=theme;InputTextBox.RequestedTheme=theme;_mdl2NativeReference.RequestedTheme=theme;if(!highContrast)QAChatLayoutRoot.Background=new SolidColorBrush(theme==ElementTheme.Dark?Color.FromArgb(255,32,32,32):Color.FromArgb(255,243,243,243));
    var actual=await ObserveRealEditorFocus(InputTextBox);var native=await ObserveRealEditorFocus(_mdl2NativeReference);
    report.AppendLine("theme="+theme+" actualRequested="+actual.Requested+" actual["+actual.Detail+"] actualBorder="+actual.Border+" thickness="+actual.Thickness+" referenceRequested="+native.Requested+" reference["+native.Detail+"] referenceBorder="+native.Border+" thickness="+native.Thickness);
    bool actualFocused=actual.Requested&&actual.Focus!=FocusState.Unfocused&&actual.State=="Focused",nativeFocused=native.Requested&&native.Focus!=FocusState.Unfocused&&native.State=="Focused";
    if(actualFocused!=nativeFocused)throw new Exception("Composer and stock editor reached different native focus states after the same enable/text/focus sequence: "+report);
    if(actualFocused){if(UiStyleService.IsMdl2&&(actual.Border!=native.Border||!actual.Thickness.Equals(native.Thickness)))throw new Exception("Actually focused MDL2 composer border differs from actually focused stock editor: "+report);}
    else{allFocused=false;report.AppendLine("INCONCLUSIVE native Focused state was not reached by either editor; no unequal-state brush comparison or real focused-state pass is claimed.");}
    if(InputTextBox.Text!="Native focus 123"||InputTextBox.SelectionStart!=2||InputTextBox.SelectionLength!=5||!ReferenceEquals(InputTextBox.Template,_mdl2NativeReference.Template))throw new Exception("Real-focus sequence reset native text, selection or template");
   }
   report.AppendLine(allFocused?"PASS same native enable/text/focus sequence reached Focused in both editors across Dark/Light/Dark; MDL2 focused border and thickness match the stock editor.":"INCONCLUSIVE actual native focus acceptance; aligned synthetic state comparisons remain separate evidence. No physical keyboard, IME, system HighContrast or WP10 acceptance is claimed.");
   await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("composer-real-focus.txt",CreationCollisionOption.ReplaceExisting),report.ToString());observations.Append(report);return allFocused;
  }
  void AssertComposerResourcePolicy(bool highContrast,StringBuilder report){
   var flags=BindingFlags.Instance|BindingFlags.NonPublic;
   var field=typeof(CX_RAI.Controls.ChatInputTextBox).GetField("_composerResources",flags);
   var dictionary=field?.GetValue(InputTextBox) as ResourceDictionary;
   if(dictionary==null)throw new Exception("Production composer resource scope is not inspectable");
   bool attached=InputTextBox.Resources.MergedDictionaries.Contains(dictionary);
   if(attached==highContrast)throw new Exception("Composer resources did not follow the real system HighContrast state");
   if(ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.TextBox","PlaceholderForeground")){
    var property=typeof(TextBox).GetProperty("PlaceholderForeground");
    var ownHint=typeof(CX_RAI.Controls.ChatInputTextBox).GetField("_placeholderForeground",flags)?.GetValue(InputTextBox);
    if(property==null||ownHint==null)throw new Exception("Composer placeholder resource policy is not inspectable");
    bool ownsHint=ReferenceEquals(property.GetValue(InputTextBox),ownHint);
    if(ownsHint==highContrast)throw new Exception("Composer placeholder brush did not return to the OS in HighContrast");
   }
   report.AppendLine("realSystemHighContrast="+highContrast+" composerResourceScopeAttached="+attached+"; no accessibility setting was changed");
  }
  async Task AssertComposerTemplateState(string state,Color background,StringBuilder report){
   var border=Descendants(InputTextBox).OfType<Border>().FirstOrDefault(element=>element.Name=="BorderElement");
   var content=Descendants(InputTextBox).OfType<Control>().FirstOrDefault(element=>element.Name=="ContentElement");
   var placeholder=Descendants(InputTextBox).OfType<FrameworkElement>().FirstOrDefault(element=>element.Name=="PlaceholderTextContentPresenter");
   if(border==null||content==null||placeholder==null)throw new Exception("Native TextBox template parts missing; state validation must not fall back to the owner properties");
   if(InputTextBox.ReadLocalValue(Control.TemplateProperty)!=DependencyProperty.UnsetValue||!ReferenceEquals(InputTextBox.Template,_mdl2NativeReference.Template))throw new Exception("Composer replaced the OS TextBox template");
   _mdl2NativeReference.RequestedTheme=InputTextBox.RequestedTheme;_mdl2NativeReference.IsEnabled=InputTextBox.IsEnabled;_mdl2NativeReference.Text=InputTextBox.Text;_mdl2NativeReference.PlaceholderText=InputTextBox.PlaceholderText;
   await Task.Delay(40);UpdateLayout();
   if(!VisualStateManager.GoToState(_mdl2NativeReference,"Normal",false))throw new Exception("Reference native Normal state is missing");
   if(!VisualStateManager.GoToState(_mdl2NativeReference,state,false))throw new Exception("Reference native state is missing: "+state);
   await Task.Delay(40);UpdateLayout();
   var nativeBorder=Descendants(_mdl2NativeReference).OfType<Border>().FirstOrDefault(element=>element.Name=="BorderElement");
   if(nativeBorder==null)throw new Exception("Reference OS TextBox border is missing");
   if(NativeCommonState(InputTextBox)!=state||NativeCommonState(_mdl2NativeReference)!=state)throw new Exception("Synthetic native state comparison was not aligned: requested="+state+" actual="+NativeStateSummary(InputTextBox)+" reference="+NativeStateSummary(_mdl2NativeReference));
   bool highContrast=new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
   var fill=border.Background as SolidColorBrush;
   var ink=content.Foreground as SolidColorBrush;
   var hint=PlaceholderBrush(placeholder) as SolidColorBrush;
   if(ink==null||hint==null)throw new Exception("Native content/placeholder foreground is not inspectable: "+state);
   report.AppendLine("OBSERVE state="+state+" actual["+NativeStateSummary(InputTextBox)+"] reference["+NativeStateSummary(_mdl2NativeReference)+"] templateBorder="+BrushSignature(border.BorderBrush)+" thickness="+border.BorderThickness+" referenceTemplateBorder="+BrushSignature(nativeBorder.BorderBrush)+" referenceThickness="+nativeBorder.BorderThickness+" ownerBorder="+BrushSignature(InputTextBox.BorderBrush)+" contentTheme="+content.RequestedTheme+" referenceContentTheme="+Descendants(_mdl2NativeReference).OfType<Control>().FirstOrDefault(element=>element.Name=="ContentElement")?.RequestedTheme);
   if(highContrast){
    var nativeContent=Descendants(_mdl2NativeReference).OfType<Control>().FirstOrDefault(element=>element.Name=="ContentElement");
    var nativeHint=Descendants(_mdl2NativeReference).OfType<FrameworkElement>().FirstOrDefault(element=>element.Name=="PlaceholderTextContentPresenter");
    if(nativeContent==null||nativeHint==null||!SameBrush(border.Background,nativeBorder.Background)||!SameBrush(border.BorderBrush,nativeBorder.BorderBrush)||!border.BorderThickness.Equals(nativeBorder.BorderThickness)||!SameBrush(content.Foreground,nativeContent.Foreground)||!SameBrush(PlaceholderBrush(placeholder),PlaceholderBrush(nativeHint)))throw new Exception("HighContrast composer resources differ from the OS template with the same owner properties: "+state);
    report.AppendLine("systemHighContrast state="+state+" OS-template fill/ink/hint/border equivalence verified");return;
   }
   if(!TransparentBrush(border.Background))throw new Exception("Composer paints a filled TextBox in "+state+": "+border.Background);
   if(UiStyleService.IsMdl2){
    if(!InputTextBox.UseSystemFocusVisuals)throw new Exception("MDL2 composer disabled system focus visuals");
    if(state=="Normal"){
     if(!TransparentBrush(border.BorderBrush))throw new Exception("Idle MDL2 editor paints an outline");
    }else if(!SameBrush(border.BorderBrush,nativeBorder.BorderBrush)||!border.BorderThickness.Equals(nativeBorder.BorderThickness))throw new Exception("MDL2 composer changed a native hover/focus/disabled border: "+state+" actual="+BrushSignature(border.BorderBrush)+" thickness="+border.BorderThickness+" native="+BrushSignature(nativeBorder.BorderBrush)+" thickness="+nativeBorder.BorderThickness+" actualState="+NativeStateSummary(InputTextBox)+" nativeState="+NativeStateSummary(_mdl2NativeReference));
   }
   double inkContrast=BrushContrast(ink,background,TemplateOpacity(content,InputTextBox));
   double hintContrast=BrushContrast(hint,background,TemplateOpacity(placeholder,InputTextBox));
   if(state!="Disabled"){
    var ownerInk=InputTextBox.Foreground as SolidColorBrush;
    if(!SameRgb(ink,ownerInk)||inkContrast<4.5)throw new Exception("Native editor ink lost its owner color or contrast: "+state+" "+ink.Color+" ratio="+inkContrast);
    if(InputTextBox.Text.Length==0&&(!SameRgb(hint,ownerInk)||hintContrast<4.5))throw new Exception("Visible composer placeholder lost its owner color or contrast: "+state+" "+hint.Color+" ratio="+hintContrast);
   }
   report.AppendLine("owner="+InputTextBox.RequestedTheme+" state="+state+" nativeFill="+(fill==null?"null":fill.Color.ToString())+" nativeInk="+ink.Color+" contrast="+inkContrast.ToString("F2")+" placeholderInk="+hint.Color+" placeholderBrushOpacity="+hint.Opacity+" placeholderTemplateOpacity="+TemplateOpacity(placeholder,InputTextBox)+" placeholderContrast="+hintContrast.ToString("F2")+" nativeBorder="+border.BorderThickness);
  }
  async Task ComposerVisualStateCases(){
   bool highContrast=new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
   var report=new StringBuilder();var originalTheme=TestSurface.RequestedTheme;var inputTheme=InputTextBox.RequestedTheme;var background=QAChatLayoutRoot.Background;string originalText=InputTextBox.Text;int selectionStart=InputTextBox.SelectionStart,selectionLength=InputTextBox.SelectionLength;bool wasEnabled=InputTextBox.IsEnabled;
   _mdl2NativeReference=new TextBox{PlaceholderText=InputTextBox.PlaceholderText,Width=InputTextBox.ActualWidth,Height=InputTextBox.ActualHeight,Opacity=0,IsHitTestVisible=false,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top};QAChatLayoutRoot.Children.Add(_mdl2NativeReference);_mdl2NativeReference.ApplyTemplate();UpdateLayout();
   try{
    AssertComposerResourcePolicy(highContrast,report);
    if(highContrast){_mdl2NativeReference.Background=InputTextBox.Background;_mdl2NativeReference.BorderBrush=InputTextBox.BorderBrush;_mdl2NativeReference.BorderThickness=InputTextBox.BorderThickness;_mdl2NativeReference.Foreground=InputTextBox.Foreground;}
    _composerRealFocusVerified=await ComposerRealFocusCases(report);
    var template=InputTextBox.Template;
    foreach(var theme in highContrast?new[]{inputTheme}:new[]{ElementTheme.Dark,ElementTheme.Light}){
     TestSurface.RequestedTheme=theme;InputTextBox.RequestedTheme=theme;var color=theme==ElementTheme.Dark?Color.FromArgb(255,32,32,32):Color.FromArgb(255,243,243,243);if(!highContrast)QAChatLayoutRoot.Background=new SolidColorBrush(color);InputTextBox.Text=string.Empty;InputTextBox.ApplyTemplate();await Task.Delay(60);UpdateLayout();
     foreach(string state in new[]{"Normal","PointerOver","Focused","Disabled"}){
      InputTextBox.IsEnabled=state!="Disabled";
      if(!VisualStateManager.GoToState(InputTextBox,state,false))throw new Exception("Native composer state is missing: "+state);
      await Task.Delay(40);UpdateLayout();await AssertComposerTemplateState(state,color,report);
     }
     InputTextBox.IsEnabled=true;InputTextBox.Text="Native focus 123";InputTextBox.Select(2,5);await Task.Delay(60);VisualStateManager.GoToState(InputTextBox,"Focused",false);await Snapshot("composer-"+theme.ToString().ToLowerInvariant()+"-focused");await AssertComposerTemplateState("Focused",color,report);
    }
    foreach(var theme in highContrast?new[]{inputTheme}:new[]{ElementTheme.Dark,ElementTheme.Light,ElementTheme.Dark}){
     TestSurface.RequestedTheme=theme;InputTextBox.RequestedTheme=theme;var color=theme==ElementTheme.Dark?Color.FromArgb(255,32,32,32):Color.FromArgb(255,243,243,243);if(!highContrast)QAChatLayoutRoot.Background=new SolidColorBrush(color);await Task.Delay(60);UpdateLayout();VisualStateManager.GoToState(InputTextBox,"Focused",false);await Task.Delay(40);await AssertComposerTemplateState("Focused",color,report);
     if(InputTextBox.Text!="Native focus 123"||InputTextBox.SelectionStart!=2||InputTextBox.SelectionLength!=5||!ReferenceEquals(InputTextBox.Template,template))throw new Exception("Synthetic focused palette refresh reset native editing state or the OS template");
    }
    if(!InputTextBox.AcceptsReturn||InputTextBox.TextWrapping!=TextWrapping.Wrap||!InputTextBox.InputScope.Names.Any(name=>name.NameValue==Windows.UI.Xaml.Input.InputScopeNameValue.Chat))throw new Exception("Native multiline/chat input contract changed");
    report.AppendLine("PASS actual OS TextBox template, "+(highContrast?"real HighContrast resource restoration and native state equivalence":"transparent Normal/PointerOver/Focused/Disabled fills, owner text/hint contrast, aligned native MDL2 hover/focus borders and synthetic focused Dark/Light/Dark refresh")+", native multiline/chat input, and text/selection/template preservation. Real-focus comparison="+(_composerRealFocusVerified?"PASS":"INCONCLUSIVE")+"; see composer-real-focus.txt. Real IME composition, physical WP10 and system HighContrast pixels remain separate device acceptance; synthetic visual states do not simulate those inputs.");
    await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("composer-native-states.txt",CreationCollisionOption.ReplaceExisting),report.ToString());
   }finally{await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("composer-native-observations.txt",CreationCollisionOption.ReplaceExisting),report.ToString());InputTextBox.IsEnabled=wasEnabled;InputTextBox.Text=originalText;InputTextBox.Select(selectionStart,selectionLength);InputTextBox.RequestedTheme=inputTheme;TestSurface.RequestedTheme=originalTheme;QAChatLayoutRoot.Background=background;SendButton.Focus(FocusState.Programmatic);VisualStateManager.GoToState(InputTextBox,wasEnabled?"Normal":"Disabled",false);if(_mdl2NativeReference!=null){QAChatLayoutRoot.Children.Remove(_mdl2NativeReference);_mdl2NativeReference=null;}}
  }
  static bool SameBrush(Brush left,Brush right){if(ReferenceEquals(left,right))return true;var a=left as SolidColorBrush;var b=right as SolidColorBrush;return a!=null&&b!=null&&a.Color.Equals(b.Color)&&a.Opacity==b.Opacity;}
  static string BrushSignature(Brush brush){if(brush==null)return "null";var color=brush.GetType().GetProperty("Color")?.GetValue(brush);var fallback=brush.GetType().GetProperty("FallbackColor")?.GetValue(brush);return brush.GetType().Name+":"+color+":"+fallback+":"+brush.Opacity;}
  static string ButtonVisualSignature(Button button){
   var report=new StringBuilder();
   foreach(var element in new DependencyObject[]{button}.Concat(Descendants(button)).OfType<FrameworkElement>()){
    Brush background=null,border=null;
    if(element is Border surface){background=surface.Background;border=surface.BorderBrush;}
    else if(element is Panel panel)background=panel.Background;
    else if(element is ContentPresenter presenter){background=presenter.Background;border=presenter.BorderBrush;}
    else if(element is Control control){background=control.Background;border=control.BorderBrush;}
    else if(element is Windows.UI.Xaml.Shapes.Shape shape){background=shape.Fill;border=shape.Stroke;}
    else continue;
    report.AppendLine((ReferenceEquals(element,button)?"Button:owner":element.GetType().Name+":"+element.Name)+":"+element.Visibility+":"+element.Opacity+":"+BrushSignature(background)+":"+BrushSignature(border));
   }
   return report.ToString();
  }
  async Task Mdl2ComposerButtonCases(){
   if(!UiStyleService.IsMdl2)return;
   bool highContrast=new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
   var report=new StringBuilder();var host=new Grid{Width=1,Height=1,Opacity=0,IsHitTestVisible=false};var reference=new Button{Background=new SolidColorBrush(Colors.Transparent),UseSystemFocusVisuals=true};host.Children.Add(reference);QAChatLayoutRoot.Children.Add(host);
   bool revealAvailable=Mdl2ControlStyles.TryApplyReveal(reference,"ButtonRevealStyle");
   try{
    Descendants(this).OfType<Button>().First(button=>button.Content as string=="Phone 360").Focus(FocusState.Programmatic);
    foreach(var command in new[]{AttachButton,VoiceInputButton,SendButton}){
     bool enabled=command.IsEnabled;var theme=command.RequestedTheme;bool sawReveal=false;
     try{
      if(!command.UseSystemFocusVisuals||!TransparentBrush(command.Background)||command.ReadLocalValue(Control.TemplateProperty)!=DependencyProperty.UnsetValue)throw new Exception("MDL2 command lost native focus, transparent base or OS template: "+command.Name);
      if(!ReferenceEquals(command.Style,reference.Style))throw new Exception("MDL2 command no longer uses the resolved OS ButtonRevealStyle/fallback: "+command.Name);
      foreach(var palette in highContrast?new[]{theme}:new[]{ElementTheme.Dark,ElementTheme.Light}){
       command.RequestedTheme=palette;reference.RequestedTheme=palette;reference.Content=command.Content;command.ApplyTemplate();reference.ApplyTemplate();await Task.Delay(60);UpdateLayout();
       if(!ReferenceEquals(command.Template,reference.Template))throw new Exception("MDL2 command replaced the OS button template: "+command.Name);
       string normal=null;
       foreach(var state in new[]{"Normal","PointerOver","Pressed","Disabled"}){
        command.IsEnabled=reference.IsEnabled=state!="Disabled";
        if(!VisualStateManager.GoToState(command,state,false)||!VisualStateManager.GoToState(reference,state,false))throw new Exception("Native Button state missing: "+command.Name+" "+state);
        await Task.Delay(40);UpdateLayout();var actual=ButtonVisualSignature(command);var expected=ButtonVisualSignature(reference);
        if(actual!=expected)throw new Exception("MDL2 command state differs from native ButtonRevealStyle/fallback: "+command.Name+" "+palette+" "+state+"\nactual:\n"+actual+"expected:\n"+expected);
        if(state=="Normal")normal=actual;else if(state!="Disabled"&&actual==normal)throw new Exception("Native hover/press feedback is missing: "+command.Name+" "+state);
        sawReveal|=actual.Contains("Reveal");report.AppendLine(command.Name+" theme="+palette+" state="+state+" nativeTemplateAndPaintEquivalent=true revealBrush="+actual.Contains("Reveal"));
       }
      }
      if(revealAvailable&&!highContrast&&!sawReveal)throw new Exception("Resolved ButtonRevealStyle contains no realized RevealBrush: "+command.Name);
     }finally{command.IsEnabled=enabled;command.RequestedTheme=theme;VisualStateManager.GoToState(command,enabled?"Normal":"Disabled",false);}
    }
    report.AppendLine("PASS actual native command template/style, transparent normal owner background and OS hover/press/disabled paint equivalence. RevealStyleAvailable="+revealAvailable+"; "+(revealAvailable?"Reveal brushes inspected where the real system palette supports them.":"The platform has no usable Reveal style; its stock Button fallback was verified.")+" Actual pointer-light tracking remains real-input/device acceptance.");
    await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("mdl2-composer-buttons.txt",CreationCollisionOption.ReplaceExisting),report.ToString());
   }finally{QAChatLayoutRoot.Children.Remove(host);}
  }
  async Task Mdl2UserMessageThemeCases(){
   if(!UiStyleService.IsMdl2)return;
   var bubble=MessagePanel.Children.OfType<Border>().First(item=>(string)item.Tag=="user");var text=(TextBlock)bubble.Child;var originalTheme=TestSurface.RequestedTheme;var report=new StringBuilder();
   var reference=(Border)Windows.UI.Xaml.Markup.XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource SystemControlBackgroundBaseLowBrush}' BorderBrush='{ThemeResource SystemControlForegroundBaseLowBrush}'><TextBlock Foreground='{ThemeResource SystemControlForegroundBaseHighBrush}'/></Border>");reference.Opacity=0;reference.IsHitTestVisible=false;QAChatLayoutRoot.Children.Add(reference);
   try{
    foreach(var theme in new[]{ElementTheme.Dark,ElementTheme.Light,ElementTheme.Dark}){
     TestSurface.RequestedTheme=theme;await Task.Delay(60);UpdateLayout();
     if(bubble.ReadLocalValue(Border.BackgroundProperty)!=DependencyProperty.UnsetValue||text.ReadLocalValue(TextBlock.ForegroundProperty)!=DependencyProperty.UnsetValue)throw new Exception("MDL2 message overrides its ThemeResource style with a local brush");
     if(!SameBrush(bubble.Background,reference.Background)||!SameBrush(bubble.BorderBrush,reference.BorderBrush)||!SameBrush(text.Foreground,((TextBlock)reference.Child).Foreground))throw new Exception("MDL2 message did not follow the native palette after theme change: "+theme);
     report.AppendLine(theme+" surface="+((SolidColorBrush)bubble.Background).Color+" ink="+((SolidColorBrush)text.Foreground).Color);
    }
    report.AppendLine("PASS actual MDL2 message background, border and text follow native ThemeResource expressions across Dark/Light/Dark; no local brush snapshots. System high-contrast remains separate device acceptance.");
    await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("mdl2-message-theme.txt",CreationCollisionOption.ReplaceExisting),report.ToString());
   }finally{TestSurface.RequestedTheme=originalTheme;QAChatLayoutRoot.Children.Remove(reference);}
  }
  static IEnumerable<FrameworkElement> LogicalElements(FrameworkElement element){
   yield return element;IEnumerable<FrameworkElement> children=Enumerable.Empty<FrameworkElement>();
   if(element is Panel panel)children=panel.Children.OfType<FrameworkElement>();else if(element is Border border&&border.Child is FrameworkElement child)children=new[]{child};else if(element is ScrollViewer scroll&&scroll.Content is FrameworkElement content)children=new[]{content};
   foreach(var item in children)foreach(var nested in LogicalElements(item))yield return nested;
  }
  async Task Mdl2DynamicThemeCases(){
   if(!UiStyleService.IsMdl2)return;
   const string sample="body `inline`\n```csharp\nint count = 1;\n```\n| A | B |\n|---|---|\n| x | y |\n$$\\frac{a}{\\sqrt{b}}$$";
   var host=new Grid();host.ColumnDefinitions.Add(new ColumnDefinition());host.ColumnDefinitions.Add(new ColumnDefinition());QAChatLayoutRoot.Children.Add(host);var report=new StringBuilder();
   try{
    var light=new StackPanel{RequestedTheme=ElementTheme.Light};var dark=new StackPanel{RequestedTheme=ElementTheme.Dark};host.Children.Add(light);Grid.SetColumn(dark,1);host.Children.Add(dark);
    foreach(var scope in new[]{light,dark}){
     var card=Mdl2ThemeResources.Apply(new Border{Child=MarkdownHelper.RenderMarkdown(sample)},"Background","SystemControlBackgroundBaseLowBrush","BorderBrush","SystemControlForegroundBaseLowBrush");scope.Children.Add(card);
     var reference=(Border)Windows.UI.Xaml.Markup.XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource SystemControlBackgroundBaseLowBrush}' BorderBrush='{ThemeResource SystemControlForegroundBaseLowBrush}'><TextBlock Foreground='{ThemeResource SystemControlForegroundBaseHighBrush}'/></Border>");scope.Children.Add(reference);reference.Opacity=0;
    }
    await Task.Delay(60);UpdateLayout();
    foreach(var scope in new[]{light,dark}){
     var card=(Border)scope.Children[0];var reference=(Border)scope.Children[1];var referenceText=(TextBlock)reference.Child;var rich=LogicalElements(card).OfType<RichTextBlock>().First();
     if(!SameBrush(card.Background,reference.Background)||!SameBrush(card.BorderBrush,reference.BorderBrush)||!SameBrush(rich.Foreground,referenceText.Foreground))throw new Exception("Shared MDL2 styles leaked another element's theme: "+scope.RequestedTheme);
     foreach(var node in LogicalElements(card)){
      if(node is TextBlock text&&text.ReadLocalValue(TextBlock.ForegroundProperty)!=DependencyProperty.UnsetValue)throw new Exception("MDL2 Markdown/formula text has a local foreground snapshot");
      if(node is RichTextBlock flow){if(flow.ReadLocalValue(RichTextBlock.ForegroundProperty)!=DependencyProperty.UnsetValue)throw new Exception("MDL2 prose has a local foreground snapshot");foreach(var run in flow.Blocks.OfType<Windows.UI.Xaml.Documents.Paragraph>().SelectMany(p=>p.Inlines).OfType<Windows.UI.Xaml.Documents.Run>())if(run.ReadLocalValue(Windows.UI.Xaml.Documents.TextElement.ForegroundProperty)!=DependencyProperty.UnsetValue)throw new Exception("MDL2 inline code has a local foreground snapshot");}
      if(node is Border border&&(border.ReadLocalValue(Border.BackgroundProperty)!=DependencyProperty.UnsetValue||border.ReadLocalValue(Border.BorderBrushProperty)!=DependencyProperty.UnsetValue))throw new Exception("MDL2 code/table/formula border has a local brush snapshot");
      if(node is Grid grid&&grid.ReadLocalValue(Grid.BorderBrushProperty)!=DependencyProperty.UnsetValue)throw new Exception("MDL2 table has a local border brush snapshot");
     }
     report.AppendLine(scope.RequestedTheme+" primary="+((SolidColorBrush)rich.Foreground).Color+" surface="+((SolidColorBrush)card.Background).Color);
    }
    var leftFlow=LogicalElements((Border)light.Children[0]).OfType<RichTextBlock>().First();var rightFlow=LogicalElements((Border)dark.Children[0]).OfType<RichTextBlock>().First();
    if(!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast&&SameBrush(leftFlow.Foreground,rightFlow.Foreground))throw new Exception("Concurrent light and dark scopes share the same resolved foreground");
    light.RequestedTheme=ElementTheme.Dark;dark.RequestedTheme=ElementTheme.Light;await Task.Delay(60);UpdateLayout();
    foreach(var scope in new[]{light,dark}){var rich=LogicalElements((Border)scope.Children[0]).OfType<RichTextBlock>().First();if(!SameBrush(rich.Foreground,((TextBlock)((Border)scope.Children[1]).Child).Foreground))throw new Exception("MDL2 Markdown did not follow an inherited theme swap");}
    report.AppendLine("PASS production Markdown/code/table/formula styles own live native resources; cached styles resolve per element and follow concurrent inherited theme swaps. Cross-dispatcher app windows and system high-contrast pixels remain device acceptance.");
    await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("mdl2-dynamic-theme.txt",CreationCollisionOption.ReplaceExisting),report.ToString());
   }finally{QAChatLayoutRoot.Children.Remove(host);}
  }
  async Task AttachCase(string name){Attach_Click(null,null);await Task.Delay(300);await Snapshot(name);var presenter=OpenMenuPresenters().FirstOrDefault();if(presenter==null)throw new Exception("Native menu presenter missing");var bounds=presenter.TransformToVisual(TestSurface).TransformBounds(new Rect(0,0,presenter.ActualWidth,presenter.ActualHeight));await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync(name+"-bounds.txt",CreationCollisionOption.ReplaceExisting),bounds.ToString());if(bounds.X<0||bounds.Right>TestSurface.ActualWidth+1)throw new Exception("Attach menu crosses the chat column: "+bounds);if(!(_composerAttachFlyout is Flyout)||!ReferenceEquals(_composerAttachFlyout.Content,_composerAttachSurface))throw new Exception("Attach menu lost its single native Flyout surface");CloseAttachMenu();}
  IEnumerable<Control> OpenMenuPresenters(){return VisualTreeHelper.GetOpenPopups(Window.Current).SelectMany(p=>Descendants(p.Child).Concat(new[]{p.Child})).OfType<Control>().Where(c=>c is MenuFlyoutPresenter||c is FlyoutPresenter);}
  async Task ModelCase(){if(ModelSelectorFlyout.Items.OfType<MenuFlyoutItem>().Count()<8)throw new Exception("Backing model catalog choices missing");OpenComposerModelMenu();var report=new StringBuilder();report.AppendLine("Actual production composer Flyout and backing model catalog; pointer selection remains real-input acceptance.");foreach(var control in new Control[]{InputTextBox,VoiceInputButton,SendButton}){Windows11VisualStyleService.StyleRoundedControl(control);foreach(var state in new[]{"Normal","PointerOver","Focused","Pressed"}){VisualStateManager.GoToState(control,state,false);await Task.Delay(40);if(UiStyleService.IsCurrent&&(control.BorderThickness.Left!=0||control.BorderThickness.Right!=0))throw new Exception("Current outline remains: "+control.Name+" "+state);report.AppendLine(control.Name+" "+state+" "+control.BorderThickness);}}await Snapshot("desktop-model-and-outlines");CloseAttachMenu();await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("model-and-outline.txt",CreationCollisionOption.ReplaceExisting),report.ToString());}
  FrameworkElement ParentPresenter(DependencyObject node){while(node!=null){if(node is FlyoutPresenter||node is MenuFlyoutPresenter)return (FrameworkElement)node;node=VisualTreeHelper.GetParent(node);}return null;}
  void Attach_Click(object s,RoutedEventArgs e){CloseSkillSuggestions();UpdateDesktopMenuBounds();OpenComposerAttachMenu();}
  void CloseSkillSuggestions(){_skillSuggestionFlyout.Hide();}
  void SkillsMenuItem_Click(object s,RoutedEventArgs e){Skills_Click(s,e);}
  void CommandApprovalMode_Click(object s,RoutedEventArgs e){ServerConfig.SetCommandApprovalMode(((MenuFlyoutItem)s).Tag as string);}
  void SetLocalComputerToggle(bool isOn){LocalComputerToggleSwitch.IsOn=isOn;_workingDirectoryEnabled=isOn;}
  System.Threading.Tasks.Task HandleLocalComputerToggleAsync(){return System.Threading.Tasks.Task.CompletedTask;}
  void AttachToggleMenuItem_Click(object s,RoutedEventArgs e){_workingDirectoryEnabled=((ToggleMenuFlyoutItem)s).IsChecked;}
  void AgentCommandMenuItem_Click(object s,RoutedEventArgs e){Status.Text="Offline QA command: "+((MenuFlyoutItem)s).Tag;}
  MenuFlyoutSubItem CreateModelReasoningMenu(string model,string label){var menu=new MenuFlyoutSubItem{Text=label,Tag=model};menu.Items.Add(new MenuFlyoutItem{Text="API default",Tag=model});return menu;}
  void UpdateModelReasoningChecks(MenuFlyoutSubItem menu){}
  void AttachMenuItem_Click(object s,RoutedEventArgs e){Status.Text="Offline QA action: "+((Button)s).Tag;}
  void ModelItem_Click(object s,RoutedEventArgs e){_selectedModel=((FrameworkElement)s).Tag?.ToString();_selectedModelDisplayName=GetModelDisplayName(_selectedModel);UpdateModelSelectorPresentation();UpdateComposerModelSelection();}
  string GetModelDisplayName(string model){return ModelSelectorFlyout.Items.OfType<MenuFlyoutItem>().FirstOrDefault(item=>string.Equals(item.Tag?.ToString(),model,StringComparison.OrdinalIgnoreCase))?.Text??model;}
  void LegacyMenuButton_Click(object s,RoutedEventArgs e){Status.Text="Offline QA action: "+((Button)s).Tag;}
  static Brush GetThemeBrush(string name,Color fallback){try{return Application.Current.Resources[name] as Brush??new SolidColorBrush(fallback);}catch{return new SolidColorBrush(fallback);}}
  async Task HeaderCases(){var report=new StringBuilder();foreach(var button in new[]{FolderSectionHeaderButton,PinnedSectionHeader,UncategorizedSectionHeaderButton,CustomLocalSectionHeaderButton}){report.AppendLine(button.Name+"="+button.ActualWidth+"x"+button.ActualHeight);if(button.ActualHeight<38)throw new Exception("Short sidebar hit target: "+button.Name);foreach(var point in new[]{new Point(24,2),new Point(24,button.ActualHeight/2),new Point(24,button.ActualHeight-2),new Point(button.ActualWidth-8,button.ActualHeight/2)}){var hit=button.TransformToVisual(Window.Current.Content).TransformPoint(point);if(!VisualTreeHelper.FindElementsInHostCoordinates(hit,Window.Current.Content).Any(element=>element==button))throw new Exception("Header hit area blocked: "+button.Name+" "+point);}VisualStateManager.GoToState(button,"PointerOver",false);}await Snapshot("sidebar-hover");report.AppendLine("PASS native hit testing at row top, center, bottom and arrow");await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("header-targets.txt",CreationCollisionOption.ReplaceExisting),report.ToString());}
  void AddMessage(string text,bool user){
   FrameworkElement content=user?(FrameworkElement)new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,IsTextSelectionEnabled=true}:MarkdownHelper.RenderMarkdown(text);
   content.Tag=MessageSelectionHost.ContentTag;
   var bubble=new Border{Child=content,Tag=user?"user":"assistant",Padding=new Thickness(12,8,12,8),Margin=new Thickness(0,6,0,6),MaxWidth=600,HorizontalAlignment=user?HorizontalAlignment.Right:HorizontalAlignment.Left,Background=new SolidColorBrush(user?Color.FromArgb(255,0,100,170):Color.FromArgb(255,48,48,48))};
   if(user){StyleMdl2UserMessage(bubble);StyleMdl2MessageText(content);}else Mdl2ThemeResources.Apply(bubble,"Background","SystemControlBackgroundBaseLowBrush");
   MessagePanel.Children.Add(bubble);
  }
  void Phone_Click(object s,RoutedEventArgs e){IsMobileDevice=true;TestSurface.Width=360;VoiceInputButton.Visibility=Visibility.Visible;SidebarPanel.Visibility=Visibility.Collapsed;UpdatePreviewLayout();UpdateModelSelectorPresentation();}
  void Desktop_Click(object s,RoutedEventArgs e){IsMobileDevice=false;TestSurface.Width=Math.Min(1120,Window.Current.Bounds.Width);VoiceInputButton.Visibility=Visibility.Visible;SidebarPanel.Visibility=Visibility.Collapsed;UpdatePreviewLayout();UpdateModelSelectorPresentation();}
  void Skills_Click(object s,RoutedEventArgs e){
   CloseAttachMenu();
   if(skillOpen){_skillSuggestionFlyout.Hide();return;}
   if(SkillSuggestionScrollViewer.Content==null){var panel=new StackPanel();_desktopSkillBackButton=CreateComposerBackAction();panel.Children.Add(_desktopSkillBackButton);panel.Children.Add(CreateDesktopMenuHeader("选择技能"));_desktopSkillListPanel=new StackPanel();ConfigureMdl2SkillList();panel.Children.Add(_desktopSkillListPanel);for(int i=0;i<10;i++)AddSkillMenuRow(CreateDesktopMenuButton("skill_"+i,new[]{"文档","电子表格","演示文稿","产品详情","CX 界面","Web 界面","通用技能"}[i%7],"\uE713"));panel.Children.Add(CreateDesktopMenuHeader("功能"));panel.Children.Add(CreateDesktopMenuButton("thinking_toggle","思考","\uE945",true));panel.Children.Add(CreateDesktopMenuButton("internet_toggle","联网搜索","\uE774",true));panel.Children.Add(CreateDesktopMenuHeader("上下文"));panel.Children.Add(CreateDesktopMenuButton("compress","压缩上下文","\uE74D"));SkillSuggestionScrollViewer.Content=panel;}
   SkillSuggestionSurface.Visibility=Visibility.Visible;UpdateSkillSuggestionFrame(true);PositionSkillSuggestions();UpdateDesktopMenuBounds();UpdateLayout();skillOpen=true;
   var placement=AttachMenuAnchor.TransformToVisual(Window.Current.Content).TransformBounds(new Rect(0,0,AttachMenuAnchor.ActualWidth,AttachMenuAnchor.ActualHeight));
   if(placement.Width<=0||placement.Height<=0)throw new Exception("Native skill popup target has no measured bounds: "+placement);
   _skillSuggestionFlyout.ShowAt(AttachMenuAnchor);
  }
  void Sidebar_Click(object s,RoutedEventArgs e){SidebarPanel.Visibility=SidebarPanel.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;SidebarPanel.Background=new SolidColorBrush(Colors.Transparent);if(SidebarPanel.Visibility==Visibility.Visible)Windows11VisualStyleService.RefreshElement(SidebarPanel);}
  void Stream_Click(object s,RoutedEventArgs e){
   if(timer!=null)timer.Stop();offset=0;streaming=true;
   live=Mdl2ThemeResources.Apply(new Border{Padding=new Thickness(12),Background=new SolidColorBrush(Color.FromArgb(255,48,48,48))},"Background","SystemControlBackgroundBaseLowBrush");MessagePanel.Children.Add(live);
   timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
   timer.Tick+=(a,b)=>{offset=Math.Min(sample.Length,offset+6);var watch=Stopwatch.StartNew();live.Child=MarkdownHelper.RenderMarkdown(sample.Substring(0,offset),isStreaming:true);((FrameworkElement)live.Child).Tag=MessageSelectionHost.ContentTag;watch.Stop();Status.Text="Streaming prefix "+offset+" / "+sample.Length+"; render "+watch.ElapsedMilliseconds+"ms";MessageScrollViewer.ChangeView(null,MessageScrollViewer.ScrollableHeight,null,true);if(offset==sample.Length){timer.Stop();streaming=false;}};timer.Start();
  }
  async void Snapshot_Click(object s,RoutedEventArgs e){await Snapshot("manual");}
  async Task Snapshot(string name){
   await Task.Delay(60);UpdateLayout();
   Windows11VisualStyleService.RefreshElement(TestSurface);
   var input=InputTextBox.TransformToVisual(TestSurface).TransformBounds(new Rect(0,0,InputTextBox.ActualWidth,InputTextBox.ActualHeight));
   var send=SendButton.TransformToVisual(TestSurface).TransformBounds(new Rect(0,0,SendButton.ActualWidth,SendButton.ActualHeight));
   var divider=ComposerDivider.TransformToVisual(TestSurface).TransformBounds(new Rect(0,0,ComposerDivider.ActualWidth,ComposerDivider.ActualHeight));var composer=ComposerSurface.TransformToVisual(TestSurface).TransformBounds(new Rect(0,0,ComposerSurface.ActualWidth,ComposerSurface.ActualHeight));
   if(ComposerDivider.Visibility!=Visibility.Visible||Math.Abs(divider.Height-1)>0.1||Math.Abs(divider.Y-composer.Y)>0.5||divider.Width<composer.Width-0.5||ComposerDivider.IsHitTestVisible)throw new Exception("Production composer divider is missing, misplaced or intercepts input: "+divider+" composer="+composer);
   if(UiStyleService.IsMdl2){var voice=VoiceInputButton.TransformToVisual(TestSurface).TransformBounds(new Rect(0,0,VoiceInputButton.ActualWidth,VoiceInputButton.ActualHeight));if(input.Right>voice.Left+0.5||voice.Right>send.Left+0.5||InputTextBox.Padding.Right!=12)throw new Exception("MDL2 composer commands overlap the native editor");}
   var columns=new[]{FolderSectionChevron,PinnedSectionChevron,UncategorizedSectionChevron,CustomLocalSectionChevron}.Select(c=>c.TransformToVisual(SidebarPanel).TransformPoint(new Point(0,0)).X).ToArray();
   var skill=skillOpen?SkillSuggestionSurface.TransformToVisual(TestSurface).TransformBounds(new Rect(0,0,SkillSuggestionSurface.ActualWidth,SkillSuggestionSurface.ActualHeight)):new Rect();
   if(skillOpen&&(skill.Bottom>input.Y+1||ComposerSurface.ActualHeight>100))throw new Exception("Native skill menu enlarged/overlapped composer: "+skill+" composer="+ComposerSurface.ActualHeight);
   var result="input="+input+"; send="+send+"; arrows="+string.Join(",",columns)+"; composer="+ComposerSurface.ActualHeight+"; divider="+divider+"; skill="+skill+"; backdrop="+SidebarOverlayBackdrop.Background?.GetType().Name+"; selection="+ConversationSelection.SelectedText;
   await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync(name+".txt",CreationCollisionOption.ReplaceExisting),result);
   var bitmap=new RenderTargetBitmap();await bitmap.RenderAsync(TestSurface);var bytes=await bitmap.GetPixelsAsync();
   var file=await ApplicationData.Current.LocalFolder.CreateFileAsync(name+".png",CreationCollisionOption.ReplaceExisting);
   using(var stream=await file.OpenAsync(FileAccessMode.ReadWrite)){var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream);encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)bitmap.PixelWidth,(uint)bitmap.PixelHeight,96,96,bytes.ToArray());await encoder.FlushAsync();}
   Status.Text=result;
  }
  async void Inspect_Click(object s,RoutedEventArgs e){var text=ConversationSelection.SelectedText??"(no coordinated selection)";await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("selection.txt",CreationCollisionOption.ReplaceExisting),text);await PersistInput();Status.Text="SELECTED: "+text;}
  void CopyConversation_Click(object s,RoutedEventArgs e){ConversationSelection.ResetSelection();ConversationCopyTextBox.Text=ConversationSelection.CopyableText;ConversationCopyOverlay.Visibility=Visibility.Visible;ConversationCopyTextBox.Focus(FocusState.Programmatic);ConversationCopyTextBox.Select(0,0);}
  void CloseConversationCopy_Click(object s,RoutedEventArgs e){ConversationCopyOverlay.Visibility=Visibility.Collapsed;ConversationCopyTextBox.Text=string.Empty;}
  async Task CopySnapshotCases(){
   CX_RAI.Models.ServerConfig.Compatibility=true;ConversationSelection.ResetSelection();MessagePanel.Children.Clear();Setup();
   ConversationCopyTextBox.Text=ConversationSelection.CopyableText;ConversationCopyOverlay.Visibility=Visibility.Visible;
   await Snapshot("phone-copy");string text=ConversationCopyTextBox.Text;
   if(!text.Contains("first cell\tsecond cell")||!text.Contains("Next user message")||!text.Contains("b"))throw new Exception("Legacy native snapshot lost table, formula or message content");
   ConversationCopyTextBox.Select(text.IndexOf("first cell"),text.IndexOf("ends here.")+4-text.IndexOf("first cell"));
   await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("native-copy-snapshot.txt",CreationCollisionOption.ReplaceExisting),"PASS legacy mode export and native character selection across table and another message\n"+ConversationCopyTextBox.SelectedText);
   CloseConversationCopy_Click(null,null);CX_RAI.Models.ServerConfig.Compatibility=false;
  }
  static bool IsNativeTable(ScrollViewer viewer){var grid=viewer.Content as Grid;return grid!=null&&grid.Children.OfType<Border>().Any(cell=>(cell.Child as TextBlock)?.Tag is MarkdownHelper.TableCellInfo);}
  async Task NativeTableWheelCases(){
   ConversationSelection.ResetSelection();Desktop_Click(null,null);var report=new StringBuilder();
   string fit="| Item | Value | Note |\n|---|---|\n"+string.Join("\n",Enumerable.Range(1,60).Select(index=>"| Row "+index+" | Native wheel target "+index+" |"))+"\n| Total | 60 | Retained |";
   string wide="| "+string.Join(" | ",Enumerable.Range(1,16).Select(index=>"Column "+index))+" |\n|"+string.Join("|",Enumerable.Repeat("---",16))+"|\n| "+string.Join(" | ",Enumerable.Range(1,16))+" |";
   foreach(double width in new[]{360d,480d,Math.Min(1120,Window.Current.Bounds.Width)}){
    TestSurface.Width=width;MessagePanel.Children.Clear();AddMessage("# Actual Markdown table viewport\n\n"+fit+"\n\n"+wide+"\n\n"+string.Join("\n\n",Enumerable.Range(1,20).Select(index=>"After table paragraph "+index+". Long conversation text retains its outer scroll viewer.")),false);await Task.Delay(120);UpdateLayout();
    var tables=Descendants(MessagePanel).OfType<ScrollViewer>().Where(IsNativeTable).ToArray();if(tables.Length!=2)throw new Exception("Real Markdown renderer did not create both native table viewports");
    var grid=(Grid)tables[0].Content;
    var last=(Border)grid.Children.Last();
    if(grid.RowDefinitions.Count!=62||grid.ColumnDefinitions.Count!=3||last.ActualWidth<95||Bounds(last).Right>Bounds(tables[0]).Right+1)
     throw new Exception("A short row or the third column disappeared at width "+width);
    if(tables[0].HorizontalScrollMode!=ScrollMode.Disabled||tables[0].HorizontalScrollBarVisibility!=ScrollBarVisibility.Disabled||tables[0].VerticalScrollMode!=ScrollMode.Disabled)throw new Exception("A fitting table still owns nested wheel scrolling at width "+width);
    if(tables[1].HorizontalScrollMode!=ScrollMode.Enabled||tables[1].HorizontalScrollBarVisibility!=ScrollBarVisibility.Auto||tables[1].VerticalScrollMode!=ScrollMode.Disabled)throw new Exception("A wide table lost native horizontal overflow at width "+width);
    if(MessageScrollViewer.ScrollableHeight<500)throw new Exception("Long Markdown fixture did not create outer vertical overflow");
    MessageScrollViewer.ChangeView(null,240,null,true);await Task.Delay(80);if(MessageScrollViewer.VerticalOffset<200)throw new Exception("Outer native conversation cannot scroll down across the table");
    MessageScrollViewer.ChangeView(null,80,null,true);await Task.Delay(80);if(MessageScrollViewer.VerticalOffset>100)throw new Exception("Outer native conversation cannot scroll up across the table");
    report.AppendLine("width="+width+" fitViewport="+tables[0].ActualWidth+" fitHorizontal="+tables[0].HorizontalScrollMode+" wideHorizontal="+tables[1].HorizontalScrollMode+" outerHeight="+MessageScrollViewer.ScrollableHeight+" programmaticUpDown=true");_nativeWheelTable=tables[0];
   }
   MessageScrollViewer.ChangeView(null,240,null,true);await Task.Delay(100);UpdateLayout();
   MessagePanel.AddHandler(UIElement.PointerWheelChangedEvent,new Windows.UI.Xaml.Input.PointerEventHandler(NativeTableWheelChanged),true);
   var viewport=MessageScrollViewer.TransformToVisual(Window.Current.Content).TransformBounds(new Rect(0,0,MessageScrollViewer.ActualWidth,MessageScrollViewer.ActualHeight));
   var table=_nativeWheelTable.TransformToVisual(Window.Current.Content).TransformBounds(new Rect(0,0,_nativeWheelTable.ActualWidth,_nativeWheelTable.ActualHeight));
   report.AppendLine("PASS real production MarkdownHelper table layout at 360/480/desktop and actual ScrollViewer.ChangeView up/down. This verifies layout/programmatic scroll, not physical wheel input.");
   report.AppendLine("WHEEL READY viewport="+viewport+" table="+table+" outerOffset="+MessageScrollViewer.VerticalOffset+". Inject real wheel down and up over a visible table cell; native-table-wheel-result.txt is only written after routed wheel deltas move the outer viewport in both directions.");
   await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("native-table-wheel-ready.txt",CreationCollisionOption.ReplaceExisting),report.ToString());await Snapshot("native-table-wheel-fixture");
  }
  async void NativeTableWheelChanged(object sender,Windows.UI.Xaml.Input.PointerRoutedEventArgs args){
   try{
    var point=args.GetCurrentPoint(_nativeWheelTable);if(point.Position.X<0||point.Position.X>_nativeWheelTable.ActualWidth||point.Position.Y<0||point.Position.Y>_nativeWheelTable.ActualHeight)return;
    int delta=point.Properties.MouseWheelDelta;double before=MessageScrollViewer.VerticalOffset;await Task.Delay(400);double after=MessageScrollViewer.VerticalOffset;
    bool moved=delta<0?after>before+0.5:delta>0&&after<before-0.5;if(delta<0&&moved)_nativeWheelDown=true;if(delta>0&&moved)_nativeWheelUp=true;
    await _nativeWheelLogGate.WaitAsync();try{
     await FileIO.AppendTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("native-table-wheel-events.txt",CreationCollisionOption.OpenIfExists),"delta="+delta+" point="+point.Position+" before="+before+" after="+after+" outerMoved="+moved+" innerHorizontal="+_nativeWheelTable.HorizontalScrollMode+" innerVertical="+_nativeWheelTable.VerticalScrollMode+"\n");
     if(_nativeWheelDown&&_nativeWheelUp)await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("native-table-wheel-result.txt",CreationCollisionOption.ReplaceExisting),"PASS actual routed wheel down and up over a fitting production Markdown table moved the outer native conversation ScrollViewer; fitting inner viewport has horizontal/vertical scrolling disabled.");
    }finally{_nativeWheelLogGate.Release();}
   }catch(Exception error){await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("native-table-wheel-failure.txt",CreationCollisionOption.ReplaceExisting),error.ToString());}
  }
  async Task StreamCases(){
   ConversationSelection.ResetSelection();MessagePanel.Children.Clear();
   live=Mdl2ThemeResources.Apply(new Border{Padding=new Thickness(12),Background=new SolidColorBrush(Color.FromArgb(255,48,48,48))},"Background","SystemControlBackgroundBaseLowBrush");MessagePanel.Children.Add(live);
   foreach(int length in new[]{52,130,190,sample.Length}){
    live.Child=MarkdownHelper.RenderMarkdown(sample.Substring(0,length),isStreaming:length!=sample.Length);((FrameworkElement)live.Child).Tag=MessageSelectionHost.ContentTag;
    await Snapshot("stream-"+length);
   }
  }
  async Task NativeSelectionCases(){
   var report=new StringBuilder();
   try{
    var type=typeof(MessageSelectionHost);const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
    type.GetMethod("RefreshParts",flags).Invoke(ConversationSelection,null);type.GetMethod("RefreshBounds",flags).Invoke(ConversationSelection,null);
    var parts=(System.Collections.IList)type.GetField("parts",flags).GetValue(ConversationSelection);
    var partType=parts[0].GetType();
    var first=partType.GetField("Start",flags).GetValue(parts[0]);var last=partType.GetField("End",flags).GetValue(parts[parts.Count-1]);
    type.GetField("anchorIndex",flags).SetValue(ConversationSelection,0);type.GetField("anchor",flags).SetValue(ConversationSelection,first);type.GetField("coordinated",flags).SetValue(ConversationSelection,true);
    type.GetMethod("Apply",flags).Invoke(ConversationSelection,new object[]{parts.Count-1,last});
    report.AppendLine("parts="+parts.Count);report.AppendLine(ConversationSelection.SelectedText);
    if(!(ConversationSelection.SelectedText??"").Contains("first cell\tsecond cell"))throw new Exception("Native selection lost table cells or tab separation");
    if(!(ConversationSelection.SelectedText??"").Contains("Next user message"))throw new Exception("Native selection lost another message");
    report.AppendLine("PASS native UWP selection across messages and table owners");
    ConversationSelection.ResetSelection();
   }catch(Exception e){report.AppendLine("FAIL "+e);}
   await FileIO.WriteTextAsync(await ApplicationData.Current.LocalFolder.CreateFileAsync("native-selection.txt",CreationCollisionOption.ReplaceExisting),report.ToString());
  }
  bool IsImageGenerationModel(string value)=>false;
'@ + $methods + $appearanceMethods + $composerMethods + "`n }`n}")

Write-Source 'App.xaml' '<Application x:Class="ChatRichQA.App" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" RequestedTheme="Dark"><Application.Resources><ResourceDictionary><ResourceDictionary.MergedDictionaries><ResourceDictionary Source="Appearance.xaml"/></ResourceDictionary.MergedDictionaries></ResourceDictionary></Application.Resources></Application>'
Write-Source 'Appearance.xaml' ([IO.File]::ReadAllText((Join-Path $root ('CX RAI/Themes/' + $(if ($UiStyle -eq 'mdl2') { 'Mdl2.xaml' } else { 'Current.xaml' })))))
Write-Source 'App.xaml.cs' @'
using Windows.ApplicationModel.Activation;
using Windows.UI.Xaml;
namespace ChatRichQA {
 public sealed partial class App:Application {
  public App(){InitializeComponent();UnhandledException+=(s,e)=>{System.Diagnostics.Debug.WriteLine(e.Exception);};}
  protected override void OnLaunched(LaunchActivatedEventArgs e){var root=new Windows.UI.Xaml.Controls.Frame();Window.Current.Content=root;CX_RAI.Services.Windows11VisualStyleService.InitializeWindow(root);root.Content=new HarnessPage();Window.Current.Activate();}
 }
}
'@
Write-Source 'OfflineServices.cs' (@'
namespace CX_RAI.Models { public static class ServerConfig {
 public static string CommandMode="auto";public static string GetCommandApprovalMode()=>CommandMode;public static void SetCommandApprovalMode(string mode){CommandMode=mode;}
 public static bool Compatibility;public static bool Get14393CompatibilityModeEnabled()=>Compatibility;
 public static string GetMaterialEffectMode()=>"on";public static bool GetWindows11VisualEffectsEnabled()=>true;public static bool GetWindows11MicaEffectEnabled()=>true;public static string GetWindows11MicaOpacityMode()=>"medium";
 public static string GetMaterialKind()=>CX_RAI.Services.UiStyleService.IsMdl2?"acrylic":"mica";public static bool HasExplicitMaterialKind()=>false;public static bool IsValidMaterialKind(string kind)=>kind=="acrylic"||kind=="mica"||kind=="native"||kind=="gaussian"||kind=="off";
 public static double GetMaterialBlurAmount()=>GetMaterialBlurAmount(GetMaterialKind());public static double GetMaterialBlurAmount(string kind)=>30;
 public static double GetMaterialDimming()=>GetMaterialDimming(GetMaterialKind());public static double GetMaterialDimming(string kind)=>0;
 public static double GetMaterialTransparency(double fallback=.32)=>GetMaterialTransparency(GetMaterialKind(),fallback);public static double GetMaterialTransparency(string kind,double fallback=.32)=>fallback;
 public static bool HasCustomMaterialAppearance()=>false;public static bool HasCustomMaterialAppearance(string kind)=>false;
 public static bool HasExplicitMaterialKind(bool sidebar)=>false;public static string GetMaterialKind(bool sidebar)=>GetMaterialKind();
 public static double GetMaterialBlurAmount(string kind,bool sidebar)=>GetMaterialBlurAmount(kind);public static double GetMaterialTransparency(string kind,double fallback,bool sidebar)=>GetMaterialTransparency(kind,fallback);public static double GetMaterialDimming(string kind,bool sidebar)=>GetMaterialDimming(kind);
 public static bool GetPointerLightEnabled()=>true;public static string NormalizeModelId(string model)=>model;public static string GetCacheScope()=>"offline-native-qa";
} }
namespace CX_RAI.Services {
 public static class UiStyleService {public static bool IsMdl2=>/*UI_STYLE*/;public static bool IsCurrent=>!IsMdl2;}
 public static class UiText {public static bool IsEnglish=>false;public static string T(string value)=>value;public static string Get(string chinese,string english,string traditional)=>chinese;}
 public static class LocalComputerService {public static bool IsSupported=>true;}
 public static class CommandBridgeService {public static bool IsSupported=>true;}
 public static class UserActivityUi {public static void TrackMenu(Windows.UI.Xaml.Controls.MenuFlyout menu,Windows.UI.Xaml.FrameworkElement page){}public static void TrackFlyout(Windows.UI.Xaml.Controls.Flyout flyout,Windows.UI.Xaml.FrameworkElement page){}}
 public static class SkillModePolicy {public static string CommandSkill(string text)=>"ponytail-audit";public static string PublicCommand(string skill,bool english)=>english?"/audit":"/审查代码";}
 public static class AppThemeService {public static bool IsDarkThemeActive()=>true;}
 public static class AccentColorService {public static Windows.UI.Color GetCurrentAccentColor(){return (Windows.UI.Color)Windows.UI.Xaml.Application.Current.Resources["SystemAccentColor"];}}
 public static class DiagnosticLog {static readonly System.Text.StringBuilder log=new System.Text.StringBuilder();public static string Events=>log.ToString();public static void Record(string message){log.AppendLine(message);}public static void Write(string category,string action,long count=0,int status=0,System.Collections.Generic.Dictionary<string,long> metrics=null){Record(category+":"+action+":"+count+":"+status);System.Diagnostics.Debug.WriteLine(category+":"+action+":"+count+":"+status);}}
 // The offline shell has no full-trust helper. Native host activation is covered by the separate backdrop QA.
 internal static class NativeHostBackdrop {internal static System.Threading.Tasks.Task<bool> EnsureEnabledAsync(bool refresh=false)=>System.Threading.Tasks.Task.FromResult(false);}
 public static class BackgroundPersonalizationService {
  public static void RefreshAll(){}
  public static bool IsCustomActive()=>false;
  public static bool TryGetBrush(out Windows.UI.Xaml.Media.Brush brush){brush=null;return false;}
  public static bool IsRootPage(Windows.UI.Xaml.Controls.Page page)=>true;
  public static bool IsSidebarSurface(Windows.UI.Xaml.FrameworkElement element)=>false;
  public static void ApplySidebarSurface(Windows.UI.Xaml.FrameworkElement element){}
  public static bool ShouldShowBackgroundInHeader(Windows.UI.Xaml.FrameworkElement element)=>false;
  public static bool ShouldShowBackgroundInSidebar()=>false;
  public static Windows.UI.Xaml.Media.Brush GetThemePageBrush()=>new Windows.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255,32,32,32));
  public static void RefreshHeaderSurfaces(Windows.UI.Xaml.DependencyObject root){}
  public static void RefreshForSystemEffectsChange(){}
  public static void ApplySidebarOverlayBackground(Windows.UI.Xaml.Controls.Border surface){}
 }
}
'@).Replace('/*UI_STYLE*/', $(if ($UiStyle -eq 'mdl2') { 'true' } else { 'false' }))
$compile = @('Helpers/MarkdownHelper.cs','Helpers/Mdl2ThemeResources.cs','Helpers/MathFormulaRenderer.cs','Helpers/MessageSelectionHost.cs','Helpers/MermaidRenderer.cs','Controls/ChatInputTextBox.cs','Services/Mdl2ControlStyles.cs','Services/PointerLightService.cs','Services/PointerLightInteraction.cs','Services/CompatibleMaterialRenderer.cs','Services/CompatibleEffectPixels.cs','Services/MaterialSymbols.cs','Services/MaterialSymbolPaths.g.cs','Services/Windows11VisualStyleService.cs','Services/ThemeCompatibilityService.cs','Services/DeviceCompatibilityService.cs','Services/MaterialEffectService.cs','Services/ForcedBackdropBrush.cs','Services/LiveDesktopBackdrop.cs','Services/WallpaperBackdropInterop.cs') | ForEach-Object {
    '<Compile Include="' + [Security.SecurityElement]::Escape((Join-Path $root ('CX RAI/' + $_))) + '"><Link>' + $_ + '</Link></Compile>'
}
Write-Source 'ChatRichQA.csproj' @"
<Project ToolsVersion="15.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
 <Import Project="`$(MSBuildExtensionsPath)\`$(MSBuildToolsVersion)\Microsoft.Common.props"/>
 <PropertyGroup>
  <Configuration>Debug</Configuration><Platform>x64</Platform><ProjectGuid>{B1F0211D-709E-44BE-BEB0-EBDBED9D99F0}</ProjectGuid>
  <OutputType>AppContainerExe</OutputType><RootNamespace>ChatRichQA</RootNamespace><AssemblyName>ChatRichQA</AssemblyName><DefaultLanguage>en-US</DefaultLanguage>
  <TargetPlatformIdentifier>UAP</TargetPlatformIdentifier><TargetPlatformVersion>10.0.19041.0</TargetPlatformVersion><TargetPlatformMinVersion>10.0.14393.0</TargetPlatformMinVersion>
  <MinimumVisualStudioVersion>14</MinimumVisualStudioVersion><VisualStudioVersion>17.0</VisualStudioVersion><FileAlignment>512</FileAlignment>
  <ProjectTypeGuids>{A5A43C5B-DE2A-4C0C-9213-0A381AF9435A};{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}</ProjectTypeGuids>
  <OutputPath>bin\x64\Debug\</OutputPath><PlatformTarget>x64</PlatformTarget><DefineConstants>DEBUG;TRACE;NETFX_CORE;WINDOWS_UWP</DefineConstants>
  <DebugSymbols>true</DebugSymbols><DebugType>full</DebugType><UseDotNetNativeToolchain>false</UseDotNetNativeToolchain>
  <AppxPackageSigningEnabled>false</AppxPackageSigningEnabled><AppxAutoIncrementPackageRevision>false</AppxAutoIncrementPackageRevision><AppxBundle>Never</AppxBundle>
  <GenerateTestArtifacts>false</GenerateTestArtifacts><GenerateAppxPackageOnBuild>true</GenerateAppxPackageOnBuild><AppxPackageDir>AppPackages/</AppxPackageDir><RestoreProjectStyle>PackageReference</RestoreProjectStyle>
  <RestoreSources>`$(UserProfile)\.nuget\packages</RestoreSources><RestoreIgnoreFailedSources>true</RestoreIgnoreFailedSources>
 </PropertyGroup>
 <ItemGroup><ApplicationDefinition Include="App.xaml"/><Page Include="HarnessPage.xaml"/><Page Include="Appearance.xaml"/><Compile Include="App.xaml.cs"/><Compile Include="HarnessPage.xaml.cs"/><Compile Include="OfflineServices.cs"/>$compile</ItemGroup>
 <ItemGroup><Content Include="Assets\*.png"/><Content Include="Assets\Mermaid\**\*"/><AppxManifest Include="Package.appxmanifest"/><PackageReference Include="Microsoft.NETCore.UniversalWindowsPlatform" Version="6.2.8"/><PackageReference Include="Win2D.uwp" Version="1.23.0"/><PackageReference Include="Newtonsoft.Json" Version="13.0.3"/></ItemGroup>
 <Import Project="`$(MSBuildExtensionsPath)\Microsoft\WindowsXaml\v`$(VisualStudioVersion)\Microsoft.Windows.UI.Xaml.CSharp.targets"/>
</Project>
"@
Write-Source 'Package.appxmanifest' (@'
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10" xmlns:mp="http://schemas.microsoft.com/appx/2014/phone/manifest" IgnorableNamespaces="uap mp">
 <Identity Name="CXRAI.ChatRich.QA" Publisher="CN=CXRAI.ChatRich.QA" Version="0.0.1.0"/>
 <mp:PhoneIdentity PhoneProductId="b949209c-79bf-47a5-ad17-1b77e7f172c5" PhonePublisherId="00000000-0000-0000-0000-000000000000"/>
 <Properties><DisplayName>CX RAI Chat Rich Offline QA</DisplayName><PublisherDisplayName>Offline QA</PublisherDisplayName><Logo>Assets\StoreLogo.png</Logo></Properties>
 <Dependencies><TargetDeviceFamily Name="Windows.Universal" MinVersion="10.0.14393.0" MaxVersionTested="10.0.19041.0"/></Dependencies>
 <Resources><Resource Language="en-US"/><Resource Language="zh-CN"/></Resources>
 <Applications><Application Id="QA" Executable="$targetnametoken$.exe" EntryPoint="ChatRichQA.App"><uap:VisualElements DisplayName="CX RAI Chat Rich Offline QA" Description="Offline layout and text-selection QA; no account or network access." BackgroundColor="#202020" Square150x150Logo="Assets\Square150x150Logo.png" Square44x44Logo="Assets\Square44x44Logo.png"/></Application></Applications>
 </Package>
'@).Replace('0.0.1.0', $QaVersion).Replace('CXRAI.ChatRich.QA', $QaIdentity).Replace(
    'b949209c-79bf-47a5-ad17-1b77e7f172c5', $(if ($QaIdentity -eq 'CXRAI.ChatRich.QA') {
        'b949209c-79bf-47a5-ad17-1b77e7f172c5'
    } else {
        $identityHash = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($QaIdentity))
        ([Guid]::new([byte[]]$identityHash[0..15])).ToString()
    }))
foreach ($name in @('StoreLogo.png','Square150x150Logo.png','Square44x44Logo.png')) {
    $scaledName = [IO.Path]::GetFileNameWithoutExtension($name) + '.scale-100.png'
    Copy-Item -LiteralPath (Join-Path $root ('CX RAI/Assets/' + $scaledName)) -Destination (Join-Path $out ('Assets/' + $name))
}
Copy-Item -LiteralPath (Join-Path $root 'CX RAI/Assets/Mermaid') -Destination (Join-Path $out 'Assets') -Recurse -Force
$evidence = @('CX RAI/Views/ChatPage.xaml','CX RAI/Views/ChatPage.xaml.cs','CX RAI/Views/ChatPage.Appearance.cs','CX RAI/Views/ChatPage.ComposerMenus.cs','CX RAI/Views/MainPage.xaml','CX RAI/Helpers/MarkdownHelper.cs','CX RAI/Helpers/Mdl2ThemeResources.cs','CX RAI/Helpers/MathFormulaRenderer.cs','CX RAI/Helpers/MessageSelectionHost.cs','CX RAI/Helpers/MermaidRenderer.cs','CX RAI/Controls/ChatInputTextBox.cs','CX RAI/Services/Mdl2ControlStyles.cs','CX RAI/Services/MaterialSymbols.cs','CX RAI/Services/MaterialSymbolPaths.g.cs','CX RAI/Services/Windows11VisualStyleService.cs','CX RAI/Services/ThemeCompatibilityService.cs','CX RAI/Services/DeviceCompatibilityService.cs','CX RAI/Services/UiStyleService.cs','CX RAI/Services/MaterialEffectService.cs','CX RAI/Services/ForcedBackdropBrush.cs','CX RAI/Services/LiveDesktopBackdrop.cs','CX RAI/Services/WallpaperBackdropInterop.cs','CX RAI/Models/ServerConfig.cs','CX RAI/Themes/Current.xaml','CX RAI/Themes/Mdl2.xaml','Tests/NewChatRichNativeHarness.ps1') | ForEach-Object { Get-FileHash -LiteralPath (Join-Path $root $_) -Algorithm SHA256 | Select-Object Path,Hash }
Write-Source 'source-hashes.json' ($evidence | ConvertTo-Json)
Write-Output "Offline QA source prepared at $out (separate identity, no network capabilities, linked production helpers)."
