param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
$appearance = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.Appearance.cs'))
$inputSource = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Controls/ChatInputTextBox.cs'))
[xml]$xaml = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml'))
$ns = [Xml.XmlNamespaceManager]::new($xaml.NameTable)
$ns.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
$input = $xaml.SelectSingleNode('//*[@x:Name="InputTextBox"]', $ns)
$actions = $xaml.SelectSingleNode('//*[@x:Name="ComposerActions"]', $ns)
$composer = $xaml.SelectSingleNode('//*[@x:Name="ComposerInputGrid"]', $ns)
$attach = $xaml.SelectSingleNode('//*[@x:Name="AttachButton"]', $ns)
$decision = $xaml.SelectSingleNode('//*[@x:Name="DecisionGrip"]', $ns)
$inputSurface = $xaml.SelectSingleNode('//*[@x:Name="ComposerInputSurface"]', $ns)
$divider = $xaml.SelectSingleNode('//*[@x:Name="ComposerDivider"]', $ns)
if ($null -eq $divider -or $divider.Height -ne '1' -or $divider.GetAttribute('Grid.Row') -ne '1' -or $divider.VerticalAlignment -ne 'Top' -or $divider.Background -ne '{ThemeResource SystemControlForegroundBaseLowBrush}' -or $divider.IsHitTestVisible -ne 'False') { throw 'A single theme-aware line must separate messages from the transparent composer' }
if ($composer.SelectNodes('*[local-name()="Grid.RowDefinitions"]/*').Count -ne 1) { throw 'All composer controls must share one row on phone and desktop' }
if ($input.AcceptsReturn -ne 'True' -or $input.TextWrapping -ne 'Wrap') { throw 'Actual phone message editing must remain multiline' }
if (($composer.SelectNodes('*[local-name()="Grid.ColumnDefinitions"]/*').Width -join ',') -ne 'Auto,*' -or
    $attach.GetAttribute('Grid.Column') -ne '0' -or $input.GetAttribute('Grid.Column') -ne '1') {
    throw 'Composer must give the editor all space to the right of the attachment button'
}
if ($actions.GetAttribute('Grid.Column') -ne '1' -or $actions.SelectNodes('*').Count -ne 2 -or $actions.HorizontalAlignment -ne 'Right' -or
    $actions.Orientation -ne 'Horizontal' -or $decision.ParentNode -ne $xaml.SelectSingleNode('//*[@x:Name="ChatLayoutRoot"]', $ns)) { throw 'Only voice/send belong in the composer; the pin grip must survive pane collapse.' }
if ($null -eq $inputSurface -or $inputSurface.Background -ne 'Transparent' -or $inputSurface.BorderThickness -ne '0' -or
    $inputSurface.CornerRadius -ne '0') { throw 'Composer input surface must remain transparent, borderless and square' }
foreach ($name in @('VoiceInputButton','SendButton')) {
    $button = $xaml.SelectSingleNode("//*[@x:Name='$name']", $ns)
    if ($button.ParentNode -ne $actions -or $button.Style -ne '{StaticResource ComposerIconButtonStyle}' -or $button.BorderThickness -ne '0' -or $button.Background -ne 'Transparent') { throw "$name must be an equally styled icon-only action inside the editor" }
    if ($button.Content.Length -ne 1) { throw "$name must contain only its icon glyph" }
}
if ($null -ne $xaml.SelectSingleNode('//*[@x:Name="ModelSelectorButton"]', $ns)) { throw 'The model selector must not consume editor width' }
$modelMenu = $xaml.SelectSingleNode('//*[@x:Name="ModelSelectorFlyout"]', $ns)
if ($modelMenu.LocalName -ne 'MenuFlyoutSubItem') { throw 'Model choices must remain a native submenu' }
foreach ($contract in @('text.TextWrapping = TextWrapping.NoWrap', 'text.MaxLines = 1', 'text.TextTrimming = TextTrimming.CharacterEllipsis')) {
    if (!$inputSource.Contains($contract)) { throw "Empty composer placeholder can enlarge phone input: $contract" }
}
if (!$inputSource.Contains('DefaultStyleKey = typeof(TextBox);') -or $inputSource -match '\bTemplate\s*=|new\s+ControlTemplate') { throw 'Composer must retain the native TextBox template, IME and editing behavior' }
if ($inputSource -match '\bActualTheme(Changed)?\b') { throw 'Composer focus styling must not introduce APIs unavailable on the 14393 minimum' }
function Method([string]$name, [string]$next, [string]$text = $source) {
    $start = $text.IndexOf('        private ' + $name)
    $end = $text.IndexOf('        private ' + $next, $start + 1)
    if ($start -lt 0 -or $end -le $start) { throw "Composer method moved: $name" }
    $text.Substring($start, $end - $start)
}
$mdl2 = Method 'void ConfigureMdl2Presentation(' 'static void RestoreMdl2Control(' $appearance
$layout = Method 'void UpdatePreviewLayout(' 'static void ApplyPreviewLayout('
$preview = Method 'static void ApplyPreviewLayout(' 'void UpdateModelSelectorPresentation('
$model = Method 'void UpdateModelSelectorPresentation(' 'void UpdateComposerPlaceholder('
$placeholder = Method 'void UpdateComposerPlaceholder(' 'static string GetModelDisplayName('
$driver = @"
using System;
enum HorizontalAlignment { Left,Right,Stretch }
enum VerticalAlignment { Center }
enum Visibility { Visible,Collapsed }
struct Thickness { public double Left,Top,Right,Bottom;public Thickness(double a):this(a,a,a,a){}public Thickness(double l,double t,double r,double b){Left=l;Top=t;Right=r;Bottom=b;} }
class FrameworkElement {public int Row,Column,ColumnSpan=1;public double Width,Height,MinWidth,MaxWidth;public Thickness Margin;public HorizontalAlignment HorizontalAlignment;public VerticalAlignment VerticalAlignment;public Visibility Visibility;public object Tag;}
class StackPanel:FrameworkElement {}
class Control:FrameworkElement {public object Background,BorderBrush,FontFamily;public Thickness Padding;public double MinHeight;public bool UseSystemFocusVisuals;}
class Button:Control {public double FontSize;}
class TextBlock:FrameworkElement {public string Text;}
class Input:Control {public double MaxHeight;public string PlaceholderText;}
class Border:FrameworkElement {public CornerRadius CornerRadius;}
struct CornerRadius {public CornerRadius(double size){}}
class FontFamily {public FontFamily(string value){}}
class SolidColorBrush {public SolidColorBrush(object color){}}
namespace Windows.UI {static class Colors {public static object Transparent=>null;}}
class ColumnDefinition {public object Width;}
static class GridLength {public static object Auto=>null;}
class MenuFlyoutSubItem {public string Text;}
class Grid {public System.Collections.Generic.List<ColumnDefinition> ColumnDefinitions = new System.Collections.Generic.List<ColumnDefinition>{new ColumnDefinition(),new ColumnDefinition()};public static void SetRow(FrameworkElement e,int v){e.Row=v;}public static void SetColumn(FrameworkElement e,int v){e.Column=v;}public static void SetColumnSpan(FrameworkElement e,int v){e.ColumnSpan=v;}}
static class Mdl2ControlStyles {public static void TryApplyReveal(Control control,string key){}}
static class ToolTipService {public static void SetToolTip(object e,string s){}}
class Window {public static Window Current=new Window();}
static class UiStyleService {public static bool IsMdl2;public static bool IsCurrent=>!IsMdl2;}
class Probe {
 public double ActualWidth;public bool IsMobileDevice;bool IsDesktopDevice=>!IsMobileDevice;
 public Grid ComposerInputGrid=new Grid();public StackPanel ComposerActions=new StackPanel{Column=1};
 public Input InputTextBox=new Input{Column=1};public Border ComposerInputSurface=new Border{Column=1},ComposerSurface=new Border(),ModeSwitchHint=new Border(),ClipboardImageSuggestionSurface=new Border(),SkillSuggestionSurface=new Border();
 public Button AttachButton=new Button(),VoiceInputButton=new Button(),SendButton=new Button();
 public Button PreviousChatTurnButton=new Button(),NextChatTurnButton=new Button(),CloseConversationOverviewButton=new Button();
 public MenuFlyoutSubItem ModelSelectorFlyout=new MenuFlyoutSubItem();public string _selectedModel="auto",_selectedModelDisplayName="Smart model";
 StackPanel WorkingDirectoryButtonsPanel=new StackPanel(),ToolPermissionButtonsPanel=new StackPanel();
 bool IsImageGenerationModel(string m){return m=="image";}void UpdateDesktopMenuBounds(){}
 void RestoreMdl2Control(Control control){}
 $mdl2
 $layout
 $preview
 $model
 $placeholder
 public Probe(){ConfigureMdl2Presentation();}
 public void Layout(double width,bool mobile){ActualWidth=width;IsMobileDevice=mobile;UpdatePreviewLayout();UpdateModelSelectorPresentation();}
}
class Program {
 static int checks;static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static int Main(){try{
  var p=new Probe();
  foreach(double width in new[]{240d,320d,360d,480d,640d}){
   p.Layout(width,true);
   Check(p.AttachButton.Column<p.InputTextBox.Column&&p.InputTextBox.Column==1&&p.ComposerActions.Column==1,"phone composer keeps only the right actions inside the flexible column");
   Check(p.ModelSelectorFlyout.Text.EndsWith(p._selectedModelDisplayName),"current model remains visible in the native submenu label");
   Check(p.InputTextBox.MinHeight==48&&p.InputTextBox.MaxHeight==104,"phone editor retains bounded multiline height");
   Check(p.SendButton.Width==44&&p.SendButton.Height==44&&p.VoiceInputButton.Width==44&&p.VoiceInputButton.Height==44,"voice/send targets are equal and touch-sized");
   Check(p.InputTextBox.Padding.Right>=p.SendButton.Width+p.VoiceInputButton.Width+8,"text cannot render under the action icons");
   Check(p.ComposerInputSurface.Margin.Left==p.InputTextBox.Margin.Left,"editor background and text remain aligned");
   Check(p.InputTextBox.PlaceholderText.Length<=18,"short phone placeholder does not wrap empty input");
  }
  p.Layout(400,false);Check(p.InputTextBox.Column==1&&p.ComposerActions.Column==1,"narrow desktop keeps the single editor row");
  p.Layout(1000,false);Check(p.InputTextBox.Column==1&&p.ComposerActions.Column==1,"wide desktop does not add a second toolbar row");
  Check(p.InputTextBox.Padding.Right==104,"the desktop editor must not reserve a third action");
  Check(p.InputTextBox.MinHeight==48&&p.InputTextBox.MaxHeight==120&&p.SendButton.Width==44&&p.VoiceInputButton.Width==44,"phone measurements do not leak after resize");
  Check(p.InputTextBox.Margin.Left==8&&p.ComposerInputSurface.Margin.Left==8,"desktop editor inset restores after resize");
  p._selectedModel="image";p.Layout(320,true);Check(!p.InputTextBox.PlaceholderText.Contains("@"),"image composer uses its image hint");
  p._selectedModelDisplayName=new string('M',200);p.Layout(240,true);Check(p.ModelSelectorFlyout.Text.EndsWith(p._selectedModelDisplayName),"long custom model name is not truncated in state or given an editor column");
  UiStyleService.IsMdl2=true;
  p=new Probe();
  foreach(double width in new[]{240d,320d,360d,640d,1000d}){
   p.Layout(width,width<480);
   Check(p.InputTextBox.Column==1&&p.ComposerInputGrid.ColumnDefinitions.Count==3&&p.ComposerActions.Column==2&&p.ComposerActions.Visibility==Visibility.Visible,"MDL2 uses one independent column for the entire action row");
   Check(p.InputTextBox.Padding.Right==12,"MDL2 text does not reserve space for overlaid controls");
   Check(p.VoiceInputButton.Margin.Left==8&&p.SendButton.Margin.Left==8,"MDL2 command columns are separated from the native editor");
   Check(p.InputTextBox.MinHeight==48&&p.SendButton.Width==44&&p.VoiceInputButton.Width==44,"MDL2 keeps bounded multiline editing and touch-sized commands");
  }
  UiStyleService.IsMdl2=false;
  Console.WriteLine("PASS: "+checks+" exact production phone/desktop composer assertions and single-line placeholder XAML contracts (not physical WP10 acceptance)");return 0;
 }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
"@
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work=Join-Path $env:TEMP ('cxrai-composer-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Execute([string]$name,[string]$body,[bool]$expected){
 $path=Join-Path $work ($name+'.cs');$exe=Join-Path $work ($name+'.exe');[IO.File]::WriteAllText($path,$body,[Text.UTF8Encoding]::new($false))
 & $csc /nologo /target:exe "/out:$exe" $path (Join-Path $PSScriptRoot 'UiTextTestDouble.cs')
 if($LASTEXITCODE){throw "Composer extraction failed: $name"}
 try{$ErrorActionPreference='Continue';$output=& $exe 2>&1;$code=$LASTEXITCODE}finally{$ErrorActionPreference='Stop'}
 if(($code -eq 0) -ne $expected){throw "Composer test $name failed: $output"}
 if($expected){$output}else{"PASS: caught composer mutation $name"}
}
Execute 'production' $driver $true
function Execute-InputState([string]$name, [string]$body, [bool]$expected) {
 $path=Join-Path $work ($name+'.cs');$exe=Join-Path $work ($name+'.exe')
 [IO.File]::WriteAllText($path,$body,[Text.UTF8Encoding]::new($false))
 & $csc /nologo /target:exe "/out:$exe" $path (Join-Path $PSScriptRoot 'ComposerInputStateHarness.cs')
 if($LASTEXITCODE){throw "Production input-state compilation failed: $name"}
 try{$ErrorActionPreference='Continue';$output=& $exe 2>&1;$code=$LASTEXITCODE}finally{$ErrorActionPreference='Stop'}
 if(($code -eq 0) -ne $expected){throw "Production input-state test $name failed: $output"}
 if($expected){$output}else{"PASS: caught input-state mutation $name"}
}
Execute-InputState 'input-state-production' $inputSource $true
if($VerifyMutations){
 foreach($mutation in @(
  @('overlap-mdl2-commands','Grid.SetColumn(ComposerActions, 2);','Grid.SetColumn(ComposerActions, 1);'),
  @('small-touch-target','control.Width = control.Height = 44;','control.Width = control.Height = 40;'),
  @('missing-action-reserve','UiStyleService.IsMdl2 ? 12 : 104','UiStyleService.IsMdl2 ? 12 : 0'),
  @('retained-pin-reserve','UiStyleService.IsMdl2 ? 12 : 104','UiStyleService.IsMdl2 ? 12 : 140'),
  @('unbounded-phone-editor','IsMobileDevice ? 104 : 120','IsMobileDevice ? 320 : 120')
 )){
  $changed=$driver.Replace($mutation[1],$mutation[2]);if($changed -ceq $driver){throw 'Composer mutation anchor missing'}
  Execute $mutation[0] $changed $false
 }
 foreach($mutation in @(
  @('independently-centered-placeholder','placeholder.VerticalAlignment = VerticalAlignment.Stretch;','placeholder.VerticalAlignment = VerticalAlignment.Center;'),
  @('zeroed-placeholder-inset','text.MaxLines = 1;','text.MaxLines = 1; text.Padding = new Thickness(Padding.Left, 0, Padding.Right, 0);'),
  @('focused-opaque-fill','"TextControlBackgroundFocused"','"MissingFocusedBackground"'),
  @('focused-black-ink','"TextControlForegroundFocused"','"MissingFocusedForeground"'),
  @('fixed-ink-after-theme-change','return brush;','return new SolidColorBrush(Colors.Black);'),
  @('foreground-resource-cycle','_placeholderForeground = CreateOwnerForegroundBrush(0.55);','_composerResources["TextControlForeground"] = foreground; _placeholderForeground = CreateOwnerForegroundBrush(0.55);'),
  @('ignore-high-contrast','bool enabled = !_accessibility.HighContrast;','bool enabled = true;'),
  @('mdl2-gray-state','bool enabled = !_accessibility.HighContrast;','bool enabled = UiStyleService.IsCurrent && !_accessibility.HighContrast;'),
  @('late-unloaded-accessibility-callback','if (_observingHighContrast) UpdateComposerResources();','UpdateComposerResources();'),
  @('ungated-placeholder-api','if (ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Controls.TextBox", "PlaceholderForeground"))','if (true)'),
  @('inline-optional-placeholder-api','[MethodImpl(MethodImplOptions.NoInlining)]',''),
  @('missing-native-hint-property','PlaceholderForeground = _placeholderForeground;',';'),
  @('overwrite-caller-placeholder','if (local == DependencyProperty.UnsetValue && PlaceholderForeground == null)','if (true)'),
  @('clear-caller-placeholder','else if (ReferenceEquals(local, _placeholderForeground))','else if (true)')
 )){
  $changed=$inputSource.Replace($mutation[1],$mutation[2]);if($changed -ceq $inputSource){throw "Input-state mutation anchor missing: $($mutation[0])"}
  Execute-InputState $mutation[0] $changed $false
 }
}
Write-Output "Evidence: $work"
Write-Output 'LIMIT: production subclass/binding policy runs against deterministic XAML doubles; native state brushes and focused text contrast are checked separately by NewChatRichNativeHarness.'
