$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$testDirectory = Join-Path ([IO.Path]::GetTempPath()) ('cxrai-pointer-light-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testDirectory)
$harness = Join-Path $testDirectory 'Runner.cs'
[IO.File]::WriteAllText($harness, @'
using System;
using System.Linq;
using CX_RAI.Services;
static class Runner {
 static int count;
 static void Check(bool condition, string message) { count++; if(!condition)throw new Exception(message); }
 static void Main() {
  Check(PointerLightInteraction.InsideEdge(1,20,180,40,60),"A hovered button should light");
  Check(!PointerLightInteraction.InsideEdge(-0.1,20,180,40,60)&&!PointerLightInteraction.InsideEdge(180,20,180,40,60),"A pointer just outside a button must not keep its outline");
  Check(!PointerLightInteraction.InsideEdge(20,40,180,40,60)&&!PointerLightInteraction.InsideEdge(80,80,180,180,60),"Empty space or the interior beyond edge falloff must stay dark");
  var state=new PointerLightInteraction();
  Check(state.Move(1,true,false,30,40)&&state.Visible,"Mouse hover did not light");
  state.End(1,true);Check(state.Visible,"Mouse click lost its hover");
  state.End(1,false);Check(!state.Visible,"Mouse exit did not hide");
  Check(!state.Move(2,false,false,30,40)&&!state.Visible,"Touch hover emitted a light");
  Check(state.Move(2,false,true,30,40)&&state.ContactId==2,"Touch press did not acquire contact");
  Check(!state.Move(3,false,true,70,80)&&state.X==30,"Second contact stole the light");
  state.End(3,false);Check(state.Visible&&state.ContactId==2,"Second contact release hid active finger");
  Check(state.Move(2,false,true,35,45)&&state.X==35&&state.Y==45,"Finger drag did not track");
  state.Suspend();Check(!state.Visible&&state.ContactId==2,"Empty background lost active finger ownership");
  Check(!state.Move(3,false,true,70,80),"Second finger stole a suspended light");
  Check(state.Move(2,false,true,40,45)&&state.Visible,"Active finger could not return to a control edge");
  state.End(2,false);Check(!state.Visible&&!state.ContactId.HasValue,"Touch release/cancel retained light");
  Check(!state.Move(4,true,false,double.NaN,5),"Invalid coordinate entered renderer");
  state.Move(4,true,false,20,30);state.Hide();Check(!state.Visible&&!state.ContactId.HasValue,"Navigation/deactivation left state active");
  const int w=240,h=160;
  var edge=new byte[w*h*4];
  Func<int,int,byte> a=(x,y)=>edge[(y*w+x)*4+3];
  CompatibleEffectPixels.Border(edge,w,h,40.5,-2,w,h,60);
  Check(a(40,0)>210&&a(60,0)>a(80,0)&&a(80,0)>a(99,0)&&a(100,0)==0,"Same edge is not locally bright with smooth decay to zero at radius");
  Check(a(20,0)==a(60,0),"Radial edge falloff is asymmetric");
  for(int y=0;y<h;y++)for(int x=0;x<w;x++) {
   int i=(y*w+x)*4;
   if(x>0&&x<w-1&&y>0&&y<h-1)Check(a(x,y)==0,"Control interior contains visible light");
   if(Math.Pow(x+.5-40.5,2)+Math.Pow(y+.5+2,2)>=3600)Check(a(x,y)==0,"Light escaped the fixed radius");
   Check(edge[i]==edge[i+3]&&edge[i+1]==edge[i+3]&&edge[i+2]==edge[i+3],"Border is not premultiplied white BGRA");
  }
  CompatibleEffectPixels.Border(edge,w,h,-2,-2,w,h,60);
  Check(a(0,0)>210&&a(20,0)==a(0,20)&&a(20,0)>a(40,0)&&a(60,0)==0,"Corner does not join two local fading edges");
  CompatibleEffectPixels.Border(edge,w,h,200,158,w,h,60);
  Check(a(40,0)==0&&a(200,h-1)>210,"Moving retained an old high-light trail");
  CompatibleEffectPixels.Border(edge,w,h,-100,-100,w,h,60);
  Check(edge.All(v=>v==0),"Distant empty space rendered light");
  CompatibleEffectPixels.Border(edge,w,h,120,80,w,h,60);
  Check(edge.All(v=>v==0),"Center of a large control filled its interior");
  var plain=CompatibleEffectPixels.Material(32,32,100,110,120,.5,0);
  var dim=CompatibleEffectPixels.Material(32,32,100,110,120,.5,.5);
  Check(plain.SequenceEqual(CompatibleEffectPixels.Material(32,32,100,110,120,.5,0)),"Texture is nondeterministic");
  for(int i=0;i<plain.Length;i+=4)Check(plain[i+3]==255&&dim[i+3]==255&&dim[i+2]<=plain[i+2],"Texture lost opacity/readability or dimming");
  bool rejected=false;try{CompatibleEffectPixels.Border(edge,2048,160,0,0,2048,160,60);}catch(ArgumentOutOfRangeException){rejected=true;}
  Check(rejected,"Unbounded software texture allocation");
  Console.WriteLine("PASS: pointer ownership, hollow local edge falloff, corners, cutoff, clearing and material pixels ("+count+" pixel/behavior assertions)");
 }
}
'@, [Text.UTF8Encoding]::new($false))
$exe = Join-Path $testDirectory 'Runner.exe'
& $compiler /nologo /target:exe /langversion:7.3 /warnaserror "/out:$exe" $harness (Join-Path $root 'CX RAI/Services/PointerLightInteraction.cs') (Join-Path $root 'CX RAI/Services/CompatibleEffectPixels.cs')
if ($LASTEXITCODE -ne 0) { throw 'Pointer/texture production source compile failed' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Pointer/texture runtime regression failed' }
$service = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/PointerLightService.cs'))
foreach ($contract in @('CreatePointLight', 'CoordinateSpace = targetVisual', '_point.Targets.Add(edge)', 'control is ButtonBase || control is SelectorItem', 'AmbientAmount = 0', 'AreEffectsSupported()', '"MaxAttenuationCutoff"', 'CreateSoftwareRenderer', 'CompatibleEffectPixels.Border', 'viewport.TransformToVisual', 'InitializePopup', 'PopupStates.Remove(_root)', 'if (_popup) Dispose()', 'PointerCanceledEvent', 'PointerCaptureLostEvent', 'HighContrastChanged', 'RemoveHandler', 'Targets.RemoveAll()', '_softwareParent?.Children.Remove(_softwareEdge)', 'IsHitTestVisible = false')) {
    if (-not $service.Contains($contract)) { throw "Pointer renderer/lifecycle integration missing: $contract" }
}
if ($service -match ':\s*XamlLight|args.Handled\s*=\s*true|CapturePointer\(|SetElementChildVisual\(_root|CoordinateSpace = rootVisual|\.Glow\(') { throw 'Pointer renderer raised the minimum API, painted a global spot or intercepted normal controls' }
$chat = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
$openedStart = $chat.IndexOf('private void AttachFlyout_Opened')
$attachAt = $chat.IndexOf('PointerLightService.InitializePopup', $openedStart)
$earlyReturn = $chat.IndexOf('return;', $openedStart)
if ($attachAt -lt $openedStart -or $attachAt -gt $earlyReturn) { throw 'All three composer popup roots must receive edge input before native material early returns' }
'LIMIT: interaction/pixel regressions and compilation are separate from WP10 device and compositor visual acceptance.'
