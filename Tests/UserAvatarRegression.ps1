param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$sourcePath = Join-Path $root 'CX RAI/Services/UserAvatarPresenter.cs'
$source = [IO.File]::ReadAllText($sourcePath)
$main = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/MainPage.xaml.cs'))
$account = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsAccountPage.xaml.cs'))
function Require([bool]$ok, [string]$message) { if (!$ok) { throw $message } }
foreach ($page in @($main,$account)) {
    Require ($page.Contains('_userAvatarPresenter.Show(') -and ($page.Contains('_userAvatarPresenter.Cancel();') -or $page.Contains('_userAvatarPresenter.Suspend();'))) 'Both avatar surfaces must share the presenter and detach on navigation.'
    Require ($page.Contains('scope == ServerConfig.GetCacheScope()') -and $page.Contains('avatar == ServerConfig.GetAvatarUrl()')) 'Avatar completion must match the current account/server/avatar.'
}
Require (!$main.Contains('AvatarTextBlock.Text = "";') -and !$account.Contains('AvatarPreviewTextBlock.Visibility = Visibility.Collapsed;')) 'Pages must not hide initials before image decoding succeeds.'
$accountNavigation = [regex]::Match($account, '(?s)protected override void OnNavigatedTo\(.*?(?=protected override void OnNavigatedFrom\()').Value
$accountReloadPattern = '(?s)bool returning = _isNavigatedAway \|\| !_hasLoadedAccount;\s*_isNavigatedAway = false;\s*if \(returning\)\s*\{\s*_isLoadingAccount = true;\s*try\s*\{\s*LoadAccount\(\);\s*\}\s*finally\s*\{\s*_isLoadingAccount = false;\s*\}\s*\}'
Require ([regex]::IsMatch($accountNavigation, $accountReloadPattern)) 'Account navigation must reload the saved avatar on first entry and return, with initialization suppression restored even if loading fails.'
if ($VerifyMutations) {
    Require (![regex]::IsMatch($accountNavigation.Replace('LoadAccount();', ''), $accountReloadPattern)) 'Missing account avatar reload escaped the integration assertion.'
    Require (![regex]::IsMatch($accountNavigation.Replace('_isNavigatedAway || !_hasLoadedAccount', '!_hasLoadedAccount'), $accountReloadPattern)) 'Missing account return/retry condition escaped the integration assertion.'
    "PASS negative controls: missing account avatar reload and return/retry condition rejected"
}
foreach ($view in @(@('MainPage.xaml','UserAvatarImageBorder'),@('SettingsAccountPage.xaml','AvatarPreviewImageBorder'))) {
    $xaml = [IO.File]::ReadAllText((Join-Path $root ('CX RAI/Views/' + $view[0])))
    Require ([regex]::IsMatch($xaml, 'x:Name="' + $view[1] + '"[^>]*Tag="UserAvatarSurface"')) 'The actual photo surface must be attached and protected from material replacement.'
}
$driver = @'
using System;
using CX_RAI.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
namespace Windows.UI.Xaml {
 public enum Visibility { Visible, Collapsed }
 public class RoutedEventArgs:EventArgs {}
 public class ExceptionRoutedEventArgs:EventArgs {public string ErrorMessage="private-avatar-path";}
 public delegate void RoutedEventHandler(object sender,RoutedEventArgs args);
 public delegate void ExceptionRoutedEventHandler(object sender,ExceptionRoutedEventArgs args);
}
namespace Windows.UI.Xaml.Controls {
 public class Border {public Brush Background=new Brush();public bool IsAttached=true;}
 public class TextBlock {public string Text;public Visibility Visibility;}
}
namespace Windows.UI.Xaml.Media {
 public class Brush {}
 public enum Stretch {UniformToFill}
 public class ImageBrush:Brush {private BitmapImage image;public BitmapImage ImageSource {get{return image;}set{image=value;if(value!=null)value.Attached=true;}}public Stretch Stretch;}
}
namespace Windows.UI.Xaml.Media.Imaging {
 public enum BitmapCreateOptions {None,IgnoreImageCache}
 public class BitmapImage {
  public static bool ThrowOnUri,FailOnUri;
  public static BitmapImage LastCreated;
  public BitmapImage(){LastCreated=this;}
  public event RoutedEventHandler ImageOpened;
  public event ExceptionRoutedEventHandler ImageFailed;
  public int DecodePixelWidth;public BitmapCreateOptions CreateOptions;public bool Attached;
  private Uri uri;public Uri UriSource {get{return uri;}set{uri=value;if(ThrowOnUri)throw new Exception("synthetic loader unavailable");if(FailOnUri)Fail();}}
  public RoutedEventHandler CaptureOpened(){return ImageOpened;}
  public ExceptionRoutedEventHandler CaptureFailed(){return ImageFailed;}
  public void Open(){if(Attached)ImageOpened?.Invoke(this,new RoutedEventArgs());}
  public void Fail(){ImageFailed?.Invoke(this,new ExceptionRoutedEventArgs());}
  public bool Detached {get{return ImageOpened==null&&ImageFailed==null;}}
 }
}
namespace CX_RAI.Services {
 static class DiagnosticLog {public static int Failures;public static void Write(string category,string action,long count=0,long status=0){if(category!="avatar")throw new Exception("unexpected diagnostic");Failures++;}}
}
class AvatarCases {
 static int assertions;
 static void Check(bool ok,string message){if(!ok)throw new Exception(message);assertions++;}
 // Observe image creation independently of whether the presenter has published it to the border.
 static BitmapImage Latest(){return BitmapImage.LastCreated;}
 static BitmapImage Displayed(Border border){var brush=border.Background as ImageBrush;return brush==null?null:brush.ImageSource;}
 static void Main(){try{Run();Console.WriteLine("PASS: "+assertions+" exact production avatar presenter assertions; UI/network are doubles, not installed UWP acceptance");}catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}}
 static void Run(){
  const string origin="https://example.invalid";
  foreach(string value in new[]{"/avatars/synthetic.jpeg","avatars/synthetic.jpeg"," /avatars/synthetic.jpeg "}) {
   Uri uri=UserAvatarPresenter.ResolveUri(origin,value);Check(uri!=null&&uri.AbsoluteUri==origin+"/avatars/synthetic.jpeg","relative avatar must resolve against the HTTPS origin");
  }
  Check(UserAvatarPresenter.ResolveUri(origin,"https://cdn.example.invalid/avatar.png").Host=="cdn.example.invalid","absolute web avatar must remain supported");
  foreach(string value in new[]{""," ","file:///C:/private.jpg","ms-appdata:///local/private.png","data:image/png,private","//other.invalid/avatar.png","https://user:secret@example.invalid/avatar.png",@"C:\private.jpg"})
   Check(UserAvatarPresenter.ResolveUri(origin,value)==null,"invalid avatar must retain initials");
  Check(UserAvatarPresenter.ResolveUri("not an origin","/avatars/a.jpeg")==null,"invalid server origin rejected");
  var border=new Border();var photo=new Border();var text=new TextBlock();var fallback=border.Background;bool current=true;
  var presenter=new UserAvatarPresenter(border,photo,text);
  presenter.Show(origin,"/avatars/one.jpeg","Ada",()=>current);var first=Latest();
  Check(text.Text=="A"&&text.Visibility==Visibility.Visible,"initials disappeared before asynchronous image success");
  Check(ReferenceEquals(border.Background,fallback)&&ReferenceEquals(Displayed(photo),first)&&first.Attached,"pending photo must be attached for native decoding while preserving the fallback");
  Check(first.UriSource.AbsoluteUri==origin+"/avatars/one.jpeg","production URI assignment changed");
  Check(first.CreateOptions==BitmapCreateOptions.IgnoreImageCache&&first.DecodePixelWidth==128,"retry reused failed image cache or decoded unbounded avatar dimensions");
  first.Open();Check(text.Visibility==Visibility.Collapsed&&ReferenceEquals(Displayed(photo),first),"successful image did not replace initials");
  presenter.Show(origin,"/avatars/one.jpeg","Ada",()=>current);
  Check(ReferenceEquals(Latest(),first)&&text.Visibility==Visibility.Collapsed&&ReferenceEquals(Displayed(photo),first),"unchanged sidebar refresh blanked a decoded photo or downloaded it again");
  var leavingFailure=first.CaptureFailed();presenter.Suspend();leavingFailure(first,new ExceptionRoutedEventArgs());
  Check(first.Detached&&text.Visibility==Visibility.Collapsed&&ReferenceEquals(Displayed(photo),first),"leaving account settings must preserve the decoded photo and ignore queued callbacks");
  presenter.Show(origin,"/avatars/one.jpeg","Ada",()=>current);
  Check(ReferenceEquals(Latest(),first)&&text.Visibility==Visibility.Collapsed,"returning to account settings reloaded the unchanged photo");
  presenter.Show(origin,"/avatars/one.jpeg","Ada",()=>current,"different-account");
  Check(!ReferenceEquals(Latest(),first)&&text.Visibility==Visibility.Visible,"same avatar path from another account reused a private photo");
  presenter.Show(origin,"/avatars/two.jpeg","Ada",()=>current);var failed=Latest();int failures=DiagnosticLog.Failures;
  var failedLateOpen=failed.CaptureOpened();
  failed.Fail();Check(text.Visibility==Visibility.Visible&&ReferenceEquals(border.Background,fallback)&&Displayed(photo)==null,"asynchronous image failure retained its photo or left a blank avatar");
  failedLateOpen(failed,new RoutedEventArgs());Check(failed.Detached&&text.Visibility==Visibility.Visible,"queued completion after terminal failure hid the fallback");
  Check(DiagnosticLog.Failures==failures+1,"asynchronous image failure was not diagnosed");
  bool retryCurrent=true;presenter.Show(origin,"/avatars/two.jpeg","Ada",()=>retryCurrent);var retry=Latest();retry.Open();Check(text.Visibility==Visibility.Collapsed,"retry after asynchronous failure did not recover");
  var lateOpen=retry.CaptureOpened();var lateFail=retry.CaptureFailed();
  presenter.Show(origin,"/avatars/new.jpeg","Bea",()=>current);var newer=Latest();retryCurrent=false;
  Check(retry.Detached&&text.Text=="B"&&text.Visibility==Visibility.Visible,"old image handlers or initials survived account/avatar replacement");
  lateOpen(retry,new RoutedEventArgs());lateFail(retry,new ExceptionRoutedEventArgs());
  Check(text.Visibility==Visibility.Visible&&ReferenceEquals(border.Background,fallback)&&ReferenceEquals(Displayed(photo),newer),"older completion changed the pending photo or hid its initials");
  newer.Open();Check(text.Visibility==Visibility.Collapsed&&ReferenceEquals(Displayed(photo),newer),"current image was not published after successful decoding");
  lateOpen(retry,new RoutedEventArgs());lateFail(retry,new ExceptionRoutedEventArgs());
  Check(text.Visibility==Visibility.Collapsed&&ReferenceEquals(Displayed(photo),newer),"older queued completion cleared an already published newer image");
  var navigationOpen=newer.CaptureOpened();var navigationFail=newer.CaptureFailed();presenter.Cancel();Check(newer.Detached,"navigation retained image handlers");
  Check(text.Visibility==Visibility.Visible&&ReferenceEquals(border.Background,fallback)&&Displayed(photo)==null,"cancel detached handlers but left the old image displayed");
  navigationOpen(newer,new RoutedEventArgs());navigationFail(newer,new ExceptionRoutedEventArgs());
  Check(text.Visibility==Visibility.Visible&&ReferenceEquals(border.Background,fallback),"queued image completion changed the navigated-away view");
  presenter.Show(origin,"/avatars/context.jpeg","Bea",()=>current);var context=Latest();current=false;context.Open();
  Check(text.Visibility==Visibility.Visible&&ReferenceEquals(border.Background,fallback)&&context.Detached,"invalid current scope did not revoke the pending image and restore fallback");current=true;
  presenter.Show(origin,"/avatars/displayed-scope.jpeg","Bea",()=>current);var displayedScope=Latest();displayedScope.Open();current=false;displayedScope.Fail();
  Check(displayedScope.Detached&&text.Visibility==Visibility.Visible&&ReferenceEquals(border.Background,fallback)&&Displayed(photo)==null,"invalid current scope retained an already displayed image");current=true;
  presenter.Show(origin,"/avatars/cancel-pending.jpeg","Bea",()=>current);var cancelPending=Latest();var cancelledOpen=cancelPending.CaptureOpened();presenter.Cancel();cancelledOpen(cancelPending,new RoutedEventArgs());
  Check(cancelPending.Detached&&text.Visibility==Visibility.Visible&&ReferenceEquals(border.Background,fallback),"cancelled pending request retained display eligibility");
  presenter.Show(origin,null,null,()=>current);Check(text.Text=="U"&&text.Visibility==Visibility.Visible&&ReferenceEquals(border.Background,fallback),"removed avatar retained the old image or hid initials");
  presenter.Show(origin,"/avatars/removed.jpeg","Bea",()=>current);var removed=Latest();removed.Open();presenter.Show(origin,"", "Bea",()=>current);
  Check(removed.Detached&&text.Visibility==Visibility.Visible&&ReferenceEquals(border.Background,fallback),"removing a loaded avatar retained its image");
  BitmapImage.FailOnUri=true;presenter.Show(origin,"/avatars/immediate.jpeg","Bea",()=>current);BitmapImage.FailOnUri=false;
  Check(text.Visibility==Visibility.Visible&&ReferenceEquals(border.Background,fallback),"load started before failure handler installation");
  BitmapImage.ThrowOnUri=true;presenter.Show(origin,"/avatars/sync.jpeg","Bea",()=>current);BitmapImage.ThrowOnUri=false;
  Check(text.Visibility==Visibility.Visible&&ReferenceEquals(border.Background,fallback),"synchronous loader failure did not retain fallback");
 }
}
'@
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path ([IO.Path]::GetTempPath()) ('cx-avatar-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$driverPath = Join-Path $work 'AvatarCases.cs'
[IO.File]::WriteAllText($driverPath,$driver,[Text.UTF8Encoding]::new($false))
$exe = Join-Path $work 'AvatarCases.exe'
& $csc /nologo /target:exe "/out:$exe" $driverPath $sourcePath
if ($LASTEXITCODE -ne 0) {throw 'Avatar production-source harness compile failed'}
& $exe
if ($LASTEXITCODE -ne 0) {throw 'Avatar presenter regression failed'}
if ($VerifyMutations) {
    $mutations = @(
        @('hide-before-open','bitmap.UriSource = uri;','initials.Visibility = Visibility.Collapsed; bitmap.UriSource = uri;'),
        @('defer-until-open','imageSurface.Background = new ImageBrush \{ ImageSource = bitmap, Stretch = Stretch.UniformToFill \};',''),
        @('lose-cancel-background','imageSurface.Background = null;',''),
        @('lose-scope-revocation','(?s)(if \(contextCurrent != null && !contextCurrent\(\)\)\s*\{)\s*Cancel\(\);','$1'),
        @('accept-stale-completion','if \(!ReferenceEquals\(active, bitmap\)\) return false;',''),
        @('stale-scope-clears-new-image','(?s)if \(!ReferenceEquals\(active, bitmap\)\) return false;\s*(if \(contextCurrent != null && !contextCurrent\(\)\)\s*\{.*?return false;\s*\})','$1 if (!ReferenceEquals(active, bitmap)) return false;'),
        @('blank-photo-on-leave','else \{ requestVersion\+\+; Detach\(\); \}','else { Cancel(); }'),
        @('reuse-other-account-photo','string.Equals\(activeContextKey, contextKey, StringComparison.Ordinal\)','true')
    )
    foreach($mutation in $mutations) {
        $changed = [regex]::Replace($source,$mutation[1],$mutation[2])
        if ($mutation[0] -in @('accept-stale-completion','stale-scope-clears-new-image')) {
            $changed = $changed.Replace('version != requestVersion || ', '')
        }
        Require ($changed -cne $source) "Mutation did not match: $($mutation[0])"
        $mutantSource=Join-Path $work ($mutation[0]+'.cs');$mutantExe=Join-Path $work ($mutation[0]+'.exe')
        [IO.File]::WriteAllText($mutantSource,$changed,[Text.UTF8Encoding]::new($false))
        & $csc /nologo /target:exe "/out:$mutantExe" $driverPath $mutantSource
        if($LASTEXITCODE -ne 0){throw "Avatar mutation did not compile: $($mutation[0])"}
        $psi=[Diagnostics.ProcessStartInfo]::new($mutantExe)
        $psi.UseShellExecute=$false;$psi.CreateNoWindow=$true;$psi.RedirectStandardOutput=$true;$psi.RedirectStandardError=$true
        $process=[Diagnostics.Process]::Start($psi)
        if(!$process.WaitForExit(10000)){$process.Kill();throw "Avatar mutation hung: $($mutation[0])"}
        $output=$process.StandardOutput.ReadToEnd()+$process.StandardError.ReadToEnd()
        [IO.File]::WriteAllText((Join-Path $work ($mutation[0]+'.log')),$output)
        Require ($process.ExitCode -ne 0) "Avatar mutation escaped: $($mutation[0])"
        $process.Dispose()
        "PASS negative control: $($mutation[0]) rejected"
    }
}
Require ([IO.File]::ReadAllText($sourcePath) -ceq $source) 'Avatar presenter changed during test; rerun final source.'
