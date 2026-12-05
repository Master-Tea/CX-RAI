param([string]$HelperPath)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (!$HelperPath) { $HelperPath = Join-Path $root 'CXRAIHelper/bin/Debug/CXRAIHelper.exe' }
$source = @'
using System;
using System.Reflection;
using System.Windows.Forms;
class Program {
 static Type pet,formType;static BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
 static void Set(string n,object v){pet.GetField(n,flags).SetValue(null,v);}
 static object Get(string n){return pet.GetField(n,flags).GetValue(null);}
 static void Call(string n,params object[] v){pet.GetMethod(n,flags).Invoke(null,v);}
 static void Check(bool ok,string s){if(!ok)throw new Exception(s);}
 [STAThread] static int Main(string[] args){try{Run(args);return 0;}catch(Exception e){while(e!=null){Console.WriteLine(e.GetType().FullName+": "+e.Message);e=e.InnerException;}return 1;}}
 static void Run(string[] args){
  pet=Assembly.LoadFrom(args[0]).GetType("CXRAIHelper.DesktopPet",true);formType=pet.GetNestedType("PetForm",BindingFlags.NonPublic);
  using(var form=(Form)Activator.CreateInstance(formType,true))using(var idle=new Timer())using(var state=new Timer()){
   Set("_form",form);Set("_idleTimer",idle);Set("_stateTimer",state);
   foreach(bool userHidden in new[]{true,false}){
    Set("_hiddenByUser",userHidden);Set("_enabled",userHidden);Set("_state","chat");Set("_mouseDownCaptured",true);
    state.Start();form.Enabled=true;
    Call("ApplyState","chat");
    Check((string)Get("_state")=="hide"&&!form.Enabled&&!form.Visible&&!state.Enabled&&!(bool)Get("_mouseDownCaptured"),"Hidden pet retained active state/input");
    Call("RestoreIfSystemHidden");Call("ReassertFrame");Check(!form.Visible,"Recovery revived a hidden pet");
    var message=Message.Create(IntPtr.Zero,0x84,IntPtr.Zero,IntPtr.Zero);var parameters=new object[]{message};
    formType.GetMethod("WndProc",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(form,parameters);
    Check(((Message)parameters[0]).Result==(IntPtr)(-1),"Hidden pet intercepted hit test");
    Call("Form_MouseDown",form,new MouseEventArgs(MouseButtons.Left,1,1,1,0));
    Call("Form_MouseUp",form,new MouseEventArgs(MouseButtons.Left,1,1,1,0));
    Check(!(bool)Get("_mouseDownCaptured"),"Hidden pet processed a click");
   }
  }
  Console.WriteLine("PASS: compiled Helper keeps user-hidden/disabled pet hidden, inactive and transparent to clicks through recovery and mouse events");
 }
}
'@
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-pet-hidden-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$file = Join-Path $work 'PetHidden.cs'; $exe = Join-Path $work 'PetHidden.exe'
[IO.File]::WriteAllText($file,$source,[Text.UTF8Encoding]::new($false))
& $csc /nologo /target:exe /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$exe" $file
if ($LASTEXITCODE) { throw 'Pet hidden harness compilation failed' }
& $exe $HelperPath
if ($LASTEXITCODE) { throw 'Pet hidden runtime test failed' }
