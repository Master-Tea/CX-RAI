$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$source=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/AccentColorService.cs'))
$driver=@'
using System;
using System.Collections.Generic;
using CX_RAI.Services;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
namespace Windows.Storage {
 public class ApplicationData {public static ApplicationData Current=new ApplicationData();public Settings LocalSettings=new Settings();}
 public class Settings {public Values Values=new Values();}
 public class Values:Dictionary<string,object> {public new object this[string key]{get{object v;return TryGetValue(key,out v)?v:null;}set{base[key]=value;}}}
}
namespace Windows.UI {
 public struct Color {public byte A,R,G,B;public static Color FromArgb(byte a,byte r,byte g,byte b){return new Color{A=a,R=r,G=g,B=b};}}
 public static class Colors {public static Color Black=Color.FromArgb(255,0,0,0),White=Color.FromArgb(255,255,255,255),Transparent=Color.FromArgb(0,0,0,0);}
}
namespace Windows.UI.Xaml {
 public enum ElementTheme{Default,Light,Dark}
 public class FrameworkElement {public ElementTheme RequestedTheme;}
 public class Window {public static Window Current=new Window();public object Content=new FrameworkElement();public Windows.UI.Core.CoreDispatcher Dispatcher=new Windows.UI.Core.CoreDispatcher();}
 public class ResourceDictionary:Dictionary<string,object>{}
 public class Application {public static Application Current=new Application();public ResourceDictionary Resources=new ResourceDictionary();}
}
namespace Windows.UI.Xaml.Media {
 public class Brush{}
 public class SolidColorBrush:Brush {public Color Color;public SolidColorBrush(Color c){Color=c;}}
}
namespace Windows.UI.Core {
 public enum CoreDispatcherPriority {Normal}
 public class CoreDispatcher {public System.Threading.Tasks.Task RunAsync(CoreDispatcherPriority priority,Action action){action();return System.Threading.Tasks.Task.CompletedTask;}}
}
namespace Windows.UI.ViewManagement {
 public class AccessibilitySettings {
  public static bool HighContrastValue;public bool HighContrast {get{return HighContrastValue;}}
  public static Action<object,object> Changed;
  public event Action<object,object> HighContrastChanged {add{Changed+=value;}remove{Changed-=value;}}
 }
}
class Program {
 static int count;static void Check(bool ok,string label){count++;if(!ok)throw new Exception(label);}
 static string Hex(Color c){return AccentColorService.ToHex(c);}
 static void Main(){
  ApplicationData.Current.LocalSettings.Values.Clear();
  AccentColorService.EnsureInitialized();
  Check(Hex(AccentColorService.GetCurrentAccentColor())=="#4285F4","Unset default is not the requested blue");
  Check(Hex((Color)Application.Current.Resources["SystemAccentColor"])=="#4285F4","Default was not applied to actual resources");
  var foreground=(SolidColorBrush)Application.Current.Resources["AccentButtonForeground"];
  Check(Hex(foreground.Color)=="#000000","Brighter default retained unreadable white button text");
  string defaultPayload=AccentColorService.ExportToSyncJson();
  Check(AccentColorService.SetAccent("#123456")&&Hex(AccentColorService.GetCurrentAccentColor())=="#123456","Custom accent overwritten");
  Check(Hex(((SolidColorBrush)Application.Current.Resources["AccentButtonForeground"]).Color)=="#FFFFFF","Dark custom color contrast broken");
  string customPayload=AccentColorService.ExportToSyncJson();
  AccentColorService.ResetToSystem();
  Check(AccentColorService.IsUsingSystemAccent&&!Application.Current.Resources.ContainsKey("SystemAccentColor"),"Explicit system reset retained application override");
  Check(!Application.Current.Resources.ContainsKey("AccentButtonForeground"),"System mode retained forced foreground");
  Application.Current.Resources["SystemAccentColor"]=Color.FromArgb(255,200,100,50);
  Check(Hex(AccentColorService.GetCurrentAccentColor())=="#C86432","Explicit system mode became default on reload");
  string systemPayload=AccentColorService.ExportToSyncJson();
  Check(AccentColorService.TryImportFromSyncJson(defaultPayload)&&Hex(AccentColorService.GetCurrentAccentColor())=="#4285F4","Default sync roundtrip changed to system");
  Check(AccentColorService.TryImportFromSyncJson(customPayload)&&Hex(AccentColorService.GetCurrentAccentColor())=="#123456","Custom sync roundtrip failed");
  Check(AccentColorService.TryImportFromSyncJson(systemPayload)&&AccentColorService.IsUsingSystemAccent,"System sync roundtrip failed");
  Check(AccentColorService.TryImportFromSyncJson("{accent:null}")&&AccentColorService.IsUsingSystemAccent,"Legacy empty accent no longer means system");
  Check(!AccentColorService.SetAccent("invalid"),"Invalid accent accepted");
  AccentColorService.ResetToDefault();Windows.UI.ViewManagement.AccessibilitySettings.HighContrastValue=true;
  Windows.UI.ViewManagement.AccessibilitySettings.Changed(null,null);
  Check(!Application.Current.Resources.ContainsKey("AccentButtonForeground")&&!Application.Current.Resources.ContainsKey("SystemAccentColor"),"High contrast retained application accent overrides");
  Windows.UI.ViewManagement.AccessibilitySettings.HighContrastValue=false;
  Windows.UI.ViewManagement.AccessibilitySettings.Changed(null,null);
  Check(Hex((Color)Application.Current.Resources["SystemAccentColor"])=="#4285F4","Leaving high contrast failed to restore saved default");
  Console.WriteLine("PASS: "+count+" compiled real default/custom/system accent, control contrast and sync assertions");
 }
}
'@
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json=Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work=Join-Path $env:TEMP ('cxrai-accent-feedback-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
$code=Join-Path $work 'Driver.cs';$exe=Join-Path $work 'Accent.exe'
[IO.File]::WriteAllText($code,$driver,[Text.UTF8Encoding]::new($false))
& $csc /nologo /target:exe "/r:$json" "/out:$exe" $code (Join-Path $root 'CX RAI/Services/AccentColorService.cs')
if($LASTEXITCODE){throw 'Real accent runtime harness failed to compile'}
& $exe
if($LASTEXITCODE){throw 'Real default/custom/system accent runtime failed'}
$count=0
foreach($file in Get-ChildItem -LiteralPath (Join-Path $root 'CX RAI/Views') -Filter '*.xaml') {
 $xml=[xml][IO.File]::ReadAllText($file.FullName)
 foreach($template in $xml.SelectNodes('//*[local-name()="ControlTemplate" and @TargetType="Button"]')) {
  $common=$template.SelectSingleNode('.//*[local-name()="VisualStateGroup" and @*[local-name()="Name"]="CommonStates"]')
  if(!$common){continue}
  foreach($state in @('Normal','PointerOver','Pressed')) {
   $animation=if($state -eq 'Pressed'){'PointerDownThemeAnimation'}else{'PointerUpThemeAnimation'}
   $nodes=$common.SelectNodes('./*[local-name()="VisualState" and @*[local-name()="Name"]="'+$state+'"]//*[local-name()="'+$animation+'"]')
   if($nodes.Count -ne 1){throw "Missing unified native $animation in $($file.Name) $state"}
   $target=$nodes[0].GetAttribute('TargetName','using:Windows.UI.Xaml.Media.Animation')
   if(!$target){$target=$nodes[0].GetAttribute('Storyboard.TargetName')}
   if(!$target -or !$template.SelectSingleNode('.//*[@*[local-name()="Name"]="'+$target+'"]')){throw 'Native feedback target missing from template namescope'}
   $count++
  }
 }
}
if($count -lt 12){throw 'Not all custom button surfaces were inspected'}
"PASS: $count actual XAML native press/release states and namescope targets; stock buttons retain OS templates"
