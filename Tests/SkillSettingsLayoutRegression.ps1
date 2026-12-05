$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsSkillPage.xaml.cs'))
[xml]$xaml = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/SettingsSkillPage.xaml'))
$ns = [Xml.XmlNamespaceManager]::new($xaml.NameTable)
$ns.AddNamespace('x','http://schemas.microsoft.com/winfx/2006/xaml')
$toggle = $xaml.SelectSingleNode('//*[@x:Name="OfficialSectionToggle"]',$ns)
if ([double]$toggle.MinHeight -lt 56 -or $toggle.Padding -ne '16,14' -or $toggle.HorizontalContentAlignment -ne 'Stretch') { throw 'Built-in section must have a tall padded full-width hit area' }
foreach($name in @('SkillSummaryCard','SkillInstallCard','SkillRootCard','NoSkillsCard')) {
    $card=$xaml.SelectSingleNode('//*[@x:Name="'+$name+'"]',$ns)
    if($card.Style -ne '{StaticResource SkillCardStyle}') {throw "Inconsistent card style: $name"}
}
$actionStyle=$xaml.SelectSingleNode('//*[@x:Key="SkillActionButtonStyle"]',$ns)
if([double]$actionStyle.SelectSingleNode('*[@Property="MinHeight"]').Value -lt 40) {throw 'Skill actions need a comfortable hit area'}
foreach($contract in @('CornerRadius = SkillCardCornerRadius()', 'new CornerRadius(Windows11VisualStyleService.IsEnabled ? 8 : 0)', 'Style = (Style)Resources["SkillCardStyle"]', 'Style = (Style)Resources["SkillActionButtonStyle"]', 'Windows11VisualStyleService.StyleRoundedControl(button)', 'Windows11VisualStyleService.RefreshElement(OfficialSectionPanel)', 'Loaded += (sender, args) => ApplySettingsAppearance();')) {
    if(!$source.Contains($contract)) {throw "Missing skill appearance contract: $contract"}
}
$start=$source.IndexOf('        private void UpdateResponsiveLayout()')
$end=$source.IndexOf('        private sealed class SkillRowLayout',$start)
if($start -lt 0 -or $end -le $start){throw 'Responsive layout extraction moved'}
$layout=$source.Substring($start,$end-$start)
$driver=@"
using System;
using System.Collections.Generic;
enum Orientation {Horizontal,Vertical} enum HorizontalAlignment {Left,Right}
struct Thickness {public double Left,Top,Right,Bottom;public Thickness(double l,double t,double r,double b){Left=l;Top=t;Right=r;Bottom=b;}}
class Element {public int Column,Row,Span=1;public Thickness Margin;public HorizontalAlignment HorizontalAlignment;}
class StackPanel:Element {public Orientation Orientation;}
class Grid {public static void SetColumnSpan(Element e,int v){e.Span=v;}public static void SetColumn(Element e,int v){e.Column=v;}public static void SetRow(Element e,int v){e.Row=v;}}
class SkillRowLayout {public Element Title=new Element(),Toggle=new Element(),Description=new Element(),Actions=new Element();}
class Probe {
 public double ActualWidth;public StackPanel RootActionsPanel=new StackPanel();public Element ClearRootButton=new Element(),SkillUrlTextBox=new Element(),InstallSkillButton=new Element();public List<SkillRowLayout> _skillRowLayouts=new List<SkillRowLayout>{new SkillRowLayout()};
 $layout
 public void Size(double width){ActualWidth=width;UpdateResponsiveLayout();}
}
class Program {
 static int checks;static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
 static int Main(){try{var p=new Probe();foreach(double w in new[]{320d,479d,480d,559d,560d,1100d,320d,1100d}){
 p.Size(w);bool narrow=w<480,compact=w<560;var row=p._skillRowLayouts[0];
 Check(p.RootActionsPanel.Orientation==(narrow?Orientation.Vertical:Orientation.Horizontal),"Directory actions fit narrow screens");
 Check(p.InstallSkillButton.Row==(narrow?1:0)&&p.InstallSkillButton.Column==(narrow?0:1)&&p.SkillUrlTextBox.Span==(narrow?2:1),"Installer controls reflow without shrinking the URL editor");
 Check(row.Title.Span==(compact?2:1)&&row.Toggle.Row==(compact?1:0)&&row.Toggle.Column==(compact?1:2),"Title and enable switch cannot squeeze each other on small screens");
 Check(row.Description.Margin.Left==(compact?0:42)&&row.Actions.Margin.Left==(compact?0:42),"Description/actions recover alignment after resize");
 }Console.WriteLine("PASS: "+checks+" exact production responsive skill-page assertions plus rounded-card and full-width hit-area contracts; visuals require user acceptance");return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
"@
$vs=& (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work=Join-Path $env:TEMP ('cxrai-skill-layout-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$path=Join-Path $work 'skills.cs';$exe=Join-Path $work 'skills.exe'
[IO.File]::WriteAllText($path,$driver,[Text.UTF8Encoding]::new($false))
& $csc /nologo /target:exe "/out:$exe" $path
if($LASTEXITCODE){throw 'Skill layout harness compilation failed'}
& $exe
if($LASTEXITCODE){throw 'Skill layout harness failed'}
