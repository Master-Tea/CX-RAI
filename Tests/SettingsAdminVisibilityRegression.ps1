$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$nav=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsPageNavigation.cs'))
$start=$nav.IndexOf('    internal sealed class SettingsCategoryDefinition')
$end=$nav.IndexOf('        public static void SetTitle(', $start)
if($start -lt 0 -or $end -le $start){throw 'Settings navigation extraction moved'}
$navigation=$nav.Substring($start,$end-$start)+"    }`n}"
foreach($path in @('CX RAI/Views/SettingsPage.xaml','CX RAI/Views/SettingsPage.xaml.cs')){
 $menu=[IO.File]::ReadAllText((Join-Path $root $path))
 if($menu.Contains('Tag="admin"') -or $menu.Contains('typeof(SettingsAdminPage)')){throw "Administrator leaked into the normal settings menu: $path"}
}
$developer=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsServerPage.xaml.cs'))
$admin=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsAdminPage.cs'))
if(!$developer.Contains('if (SettingsPageNavigation.IsServerMenuUnlocked) Frame.Navigate(typeof(SettingsAdminPage));') -or !$admin.Contains('if (!SettingsPageNavigation.IsServerMenuUnlocked)')){throw 'Nested administrator navigation bypassed developer unlock'}
$stubs=@'
using System;
using System.Linq;
using System.Collections.Generic;
using CX_RAI.Services;
namespace CX_RAI.Services {static class UiText {public static string T(string s)=>s;}static class DeviceCompatibilityService {public static bool IsWindowsMobile;}}
namespace CX_RAI.Views {
class SettingsPage{} class SettingsDevicesPage{} class SettingsGeneralPage{} class SettingsCustomApiPage{} class SettingsAccountPage{}
class SettingsPersonalizationPage{} class SettingsMemoryPage{} class SettingsSkillPage{} class SettingsNotificationsPage{}
class SettingsDesktopPage{} class SettingsStoragePage{} class SettingsServerPage{} class SettingsAdminPage{} class SettingsAboutPage{}
'@
$driver=@'
class Program {
 static void Check(bool value,string name){if(!value)throw new Exception(name);}
 static void Main(){
  Check(!CX_RAI.Views.SettingsPageNavigation.Categories.Any(c=>c.Key=="admin"||c.PageType==typeof(CX_RAI.Views.SettingsAdminPage)),"Administrator must not appear as a top-level category, including after unlock");
  foreach(bool mobile in new[]{false,true}){
   CX_RAI.Services.DeviceCompatibilityService.IsWindowsMobile=mobile;
   Check(CX_RAI.Services.SettingsSearchService.Search("admin").Count==0&&CX_RAI.Services.SettingsSearchService.Search("管理员面板").Count==0,"Locked settings search exposed administrator");
  }
  Check(CX_RAI.Views.SettingsPageNavigation.IsSettingsPage(typeof(CX_RAI.Views.SettingsAdminPage)),"Nested administrator page lost back/cache navigation semantics");
  CX_RAI.Views.SettingsPageNavigation.UnlockServerMenu();
  var result=CX_RAI.Services.SettingsSearchService.Search("admin").Single();
  Check(result.PageType==typeof(CX_RAI.Views.SettingsServerPage)&&result.CategoryKey=="server","Unlocked administrator search must enter Developer options first");
  Console.WriteLine("PASS: actual settings categories and search hide administration until developer unlock; nested navigation retains settings identity");
 }
}
'@
$work=Join-Path $env:TEMP ('cx-admin-visibility-'+[guid]::NewGuid().ToString('N'));[void][IO.Directory]::CreateDirectory($work)
$vs=& (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$path=Join-Path $work 'navigation.cs';$exe=Join-Path $work 'navigation.exe'
[IO.File]::WriteAllText($path,$stubs+$navigation+$driver,[Text.UTF8Encoding]::new($false))
& $csc /nologo /target:exe "/out:$exe" $path (Join-Path $root 'CX RAI/Services/SettingsSearchService.cs')
if($LASTEXITCODE){throw 'Settings visibility source compile failed'}
& $exe
if($LASTEXITCODE){throw 'Settings visibility regression failed'}
