param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
function Read([string]$path) { Get-Content -LiteralPath (Join-Path $root $path) -Raw -Encoding UTF8 }
$chat = Read 'CX RAI/Views/ChatPage.xaml'
[xml]$chatXml = $chat
$ns = [Xml.XmlNamespaceManager]::new($chatXml.NameTable)
$ns.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
$modelMenu = $chatXml.SelectSingleNode('//*[@x:Name="ModelSelectorFlyout"]', $ns)
$attachMenu = $chatXml.SelectSingleNode('//*[@x:Name="AttachFlyout"]', $ns)
$autoMenu = $modelMenu.SelectSingleNode('*[local-name()="MenuFlyoutSubItem" and @Tag="auto"]')
if ($modelMenu.LocalName -ne 'MenuFlyoutSubItem' -or $modelMenu.ParentNode -ne $attachMenu -or $autoMenu.Text -ne '智能模型' -or $autoMenu.LocalName -ne 'MenuFlyoutSubItem') { throw 'Smart model must be selected from the native + submenu' }
if ($null -ne $chatXml.SelectSingleNode('//*[@x:Name="ModelSelectorButton"]', $ns)) { throw 'A standalone model selector must not consume composer width' }
if (-not (Read 'CX RAI/Views/SettingsGeneralPage.xaml').Contains('Content="智能模型" Tag="auto"')) { throw 'Default Smart Model setting label missing' }
$models = @('deepseek-v4.1-flash', 'gpt-6.2-sol', 'gpt-6.2-astra')
$page = Read 'CX RAI/Views/ChatPage.xaml.cs'
foreach ($path in @('CX RAI/Views/ChatPage.xaml', 'CX RAI/Views/SettingsGeneralPage.xaml')) {
    $text = Read $path
    foreach ($model in $models) { if (-not $text.Contains('Tag="' + $model + '"')) { throw "Missing $model in $path" } }
    foreach ($retired in @('claude-sonnet-5','gemini-3.6-flash-low','nemotron-3-ultra','gpt-image-2','kolors-free')) {
        if ($text.Contains('Tag="' + $retired + '"')) { throw "Retired selection $retired in $path" }
    }
}
foreach ($model in $models) {
    $item = $modelMenu.SelectSingleNode('*[local-name()="MenuFlyoutSubItem" and @Tag="' + $model + '"]')
    if ($null -eq $item -or $item.LocalName -ne 'MenuFlyoutSubItem') { throw "Disconnected native model choice $model" }
}
$config = Read 'CX RAI/Models/ServerConfig.cs'
if ($config -notmatch '(?s)case "mixed":\s*case "max": return "max";') { throw 'Legacy reasoning profile must migrate to max' }
$general = Read 'CX RAI/Views/SettingsGeneralPage.xaml'
if (-not $general.Contains('Text="max"') -or -not $general.Contains('Text="自适应"')) { throw 'Thinking settings must expose adaptive and max tiers' }
if (-not $general.Contains('258,000') -and $general.Contains('272,000') -and $general.Contains('软阈值不是上下文硬上限')) { throw 'Unified context explanation missing' }
$account = Read 'CX RAI/Views/SettingsAccountPage.xaml'
foreach ($limit in @('3 / 50 / 80', '50 / 100 / 200')) { if (-not $account.Contains($limit)) { throw "Missing allowance $limit" } }
if (-not $account.Contains('滚动 24 小时') -or -not $account.Contains('Web 与 CX RAI 共用额度')) { throw 'Account-wide rolling allowance explanation missing' }
if (-not $page.Contains('chatEvent.Type == "context_compressed"')) { throw 'Compression event notification missing' }
$service = Read 'CX RAI/Services/ChatService.cs'
if (-not $service.Contains('contextWindow = RuntimeModelCatalog.Resolve(normalizedModel).HardLimit') -or -not $service.Contains('autoContextCompression = true')) { throw 'Official server context contract missing' }
'PASS: native Smart plus dynamic model catalog, retired-model removal, adaptive/low defaults, shared rolling quotas, dynamic soft/hard context contract'

function Extract([string]$text,[string]$first,[string]$next){
 $start=$text.IndexOf('        private '+$first);$end=$text.IndexOf('        '+$next,$start+1)
 if($start -lt 0 -or $end -le $start){throw "Model policy extraction moved: $first"}
 $text.Substring($start,$end-$start)
}
$normal=Extract $config 'static string NormalizeReasoningProfile(' 'public static string NormalizeModelId('
$generalSource=Read 'CX RAI/Views/SettingsGeneralPage.xaml.cs'
$toSlider=Extract $generalSource 'static double GetReasoningProfileSliderValue(' 'private static string GetReasoningProfileForSliderValue('
$fromSlider=Extract $generalSource 'static string GetReasoningProfileForSliderValue(' 'private void SidebarMenuFontSizeComboBox_SelectionChanged('
$display=Extract $page 'static string GetModelDisplayName(' 'private static bool IsImageGenerationModel('
$present=Extract $page 'void UpdateModelSelectorPresentation(' 'private void UpdateComposerPlaceholder('
$thinkingStart=$config.IndexOf('        public static bool GetThinkingModeEnabled()')
$thinkingEnd=$config.IndexOf('        public static string GetReasoningProfile()', $thinkingStart)
if($thinkingStart -lt 0 -or $thinkingEnd -le $thinkingStart){throw 'Thinking preference implementation moved'}
$thinking=$config.Substring($thinkingStart,$thinkingEnd-$thinkingStart)
$preferencesStart=$config.IndexOf('        public static string GetDefaultModel()')
$preferencesEnd=$config.IndexOf('        private static string NormalizeReasoningProfile(', $preferencesStart)
$preferences=$config.Substring($preferencesStart,$preferencesEnd-$preferencesStart)
$modelStart=$config.IndexOf('        public static string NormalizeModelId(')
$modelEnd=$config.IndexOf('        public static double GetChatFontSize()', $modelStart)
$modelIds=$config.Substring($modelStart,$modelEnd-$modelStart)
$select=Extract $page 'void SetSelectedModel(' 'private async void ChatPage_SizeChanged('
$apply=Extract $page 'void ApplyThinkingSelection(' 'private void InternetSearchToggleSwitch_Toggled('
$modelClick=Extract $page 'async void ModelItem_Click(' 'private void SetSelectedModel('
if ($modelClick.IndexOf('ServerConfig.SetDefaultModel(_selectedModel);') -lt $modelClick.IndexOf('SetSelectedModel(model, displayName);') -or $select.Contains('ServerConfig.SetDefaultModel(')) { throw 'Only explicit model picks should persist the normalized preference' }
if (!$page.Contains('ApplyThinkingSelection(!ServerConfig.GetThinkingModeEnabled());') -or !$page.Contains('ApplyThinkingSelection(ThinkingModeToggleSwitch.IsOn);')) { throw 'Both thinking controls must use the supported model policy' }
$driver=@"
using System;
class SettingsValues : System.Collections.Generic.Dictionary<string,object> {public new object this[string key]{get{return ContainsKey(key)?base[key]:null;}set{base[key]=value;}}}
class LocalSettings {public SettingsValues Values=new SettingsValues();}
class ApplicationData {public static ApplicationData Current=new ApplicationData();public LocalSettings LocalSettings=new LocalSettings();}
class MenuFlyoutSubItem {public string Text;}
static class ToolTipService {public static string Last;public static void SetToolTip(object target,string text){Last=text;}}
class CustomApi {public bool IsConfigured;public string DisplayName;}
static class CustomApiConfig {
 public static bool IsCustomModelId(string model){return (model??"").StartsWith("custom:");}
 public static bool HasValidConfiguration(string model){return model=="custom:qa";}
 public static CustomApi GetByModelId(string model){return model=="custom:qa"?new CustomApi{IsConfigured=true,DisplayName="QA custom model"}:null;}
}
class RuntimeModel {public string Name;public bool CanDisableThinking,SupportsThinking=true;public string[] Profiles=new[]{"auto","low","medium","high","max"};}
static class RuntimeModelCatalog {public static string SmartEffort="auto";public static RuntimeModel Find(string id){return null;}public static RuntimeModel Resolve(string id){return new RuntimeModel{CanDisableThinking=id!="gpt-6.2-sol"&&id!="gpt-6.2-astra"};}public static RuntimeModel ResolveForThinkingMode(string id,bool on){return Resolve(id);}public static string NormalizeProfile(string id,string p){return p=="low"&&id=="deepseek-v4.1-flash"?"auto":p;}}
static class ServerConfig {
 const string DefaultModelKey="default",ThinkingModeEnabledKey="thinking",ReasoningProfileKey="reasoning";
 $preferences
 $normal
 $modelIds
 public static string Profile(string value){return NormalizeReasoningProfile(value);}
}
static class PromptPolicy {public static bool IsResearch(string value){return value=="research";}}
static class FileLibraryService {public static string AccountContext="fixture";}
class ResearchConfig {public string Mode="deep";public string[] AgentModels=new string[0];public int MaxRounds=2;}
class Label {public string Text;}
class Probe {
 Label _contextPolicyLabel;string ContextPolicyDescription(){return "";}
 string _selectedModel="auto",_researchAccount="fixture";ResearchConfig _researchOptions=null;
 public string LastHint;public bool Toggle;
 public MenuFlyoutSubItem ModelSelectorFlyout=new MenuFlyoutSubItem();object AttachButton=new object();string _selectedModelDisplayName;
 $toSlider
 $fromSlider
 $display
 $present
 $select
 $apply
 void NormalizeSelectedReasoningProfile(){string p=RuntimeModelCatalog.NormalizeProfile(_selectedModel,ServerConfig.GetReasoningProfile());if(p!=null)ServerConfig.SetReasoningProfile(p);} void SetThinkingModeToggle(bool value){Toggle=value;} void ShowModeSwitchHint(string value){LastHint=value;}
 void UpdateDesktopModelMenuSelection(){} void UpdateComposerPlaceholder(){}
 public void Select(string model){SetSelectedModel(model);} public string Model{get{return _selectedModel;}}
 public void Thinking(bool value){ApplyThinkingSelection(value);}
 public static string Profile(string value){return ServerConfig.Profile(value);}
 public static double ToSlider(string value){return GetReasoningProfileSliderValue(value);}
 public static string FromSlider(double value){return GetReasoningProfileForSliderValue(value);}
 public static string Display(string value){return GetModelDisplayName(value);}
 public void Show(string model){_selectedModelDisplayName=GetModelDisplayName(model);UpdateModelSelectorPresentation();}
}
class Program {
 static int checks;static void Check(bool v,string m){checks++;if(!v)throw new Exception(m);}
 static int Main(){try{
 Check(ServerConfig.GetDefaultModel()=="auto"&&!ServerConfig.GetThinkingModeEnabled()&&ServerConfig.GetReasoningProfile()=="auto","first use must start Smart Model with thinking off");
 ServerConfig.SetThinkingModeEnabled(true);Check(ServerConfig.GetThinkingModeEnabled(),"manual thinking opt-in must survive reload");
 ServerConfig.SetThinkingModeEnabled(false);Check(!ServerConfig.GetThinkingModeEnabled(),"manual thinking opt-out must survive reload");
 foreach(var value in new string[]{null,"","unknown"})Check(Probe.Profile(value)=="auto","invalid profiles must fall back to adaptive");
 foreach(var value in new string[]{"mixed"," MAX ","max"})Check(Probe.Profile(value)=="max","explicit and legacy max profiles must remain max");
 Check(Probe.Profile("adaptive")=="auto"&&Probe.Profile(" Auto ")=="auto","adaptive aliases must remain adaptive");
 var tiers=new[]{"auto","low","medium","high","max"};for(int i=0;i<tiers.Length;i++){Check(Probe.ToSlider(tiers[i])==i,"tier slider forward mapping "+tiers[i]);Check(Probe.FromSlider(i)==tiers[i],"tier slider reverse mapping "+tiers[i]);Check(Probe.Profile(Probe.FromSlider(i))==tiers[i],"profile round trip "+tiers[i]);}
 Check(Probe.ToSlider(null)==0&&Probe.ToSlider("mixed")==4,"unknown slider must be adaptive and mixed must retain max");
 ServerConfig.SetDefaultModel("gpt-6-sol");ServerConfig.SetReasoningProfile("high");Check(ServerConfig.GetDefaultModel()=="gpt-6.2-sol"&&ServerConfig.GetReasoningProfile()=="high","last model/profile did not persist and normalize");
 foreach(var old in new[]{"gpt-6-astra","gpt-6.1-sol"}){ServerConfig.SetDefaultModel(old);Check(ServerConfig.GetDefaultModel()==(old.EndsWith("astra")?"gpt-6.2-astra":"gpt-6.2-sol") && ServerConfig.GetReasoningProfile()=="high","failed to migrate saved model and effort: "+old);}
 ServerConfig.SetDefaultModel("custom:qa");Check(ServerConfig.GetDefaultModel()=="custom:qa","configured custom preference was lost");ServerConfig.SetDefaultModel("custom:missing");Check(ServerConfig.GetDefaultModel()=="auto","removed custom endpoint must fall back safely");
 var choice=new Probe();ServerConfig.SetThinkingModeEnabled(false);choice.Select("gpt-6-sol");Check(choice.Model=="gpt-6.2-sol"&&ServerConfig.GetThinkingModeEnabled()&&ServerConfig.GetReasoningProfile()=="low","selecting Sol with old off preference must enable low");
 ServerConfig.SetReasoningProfile("high");choice.Thinking(false);Check(ServerConfig.GetThinkingModeEnabled()&&ServerConfig.GetReasoningProfile()=="high"&&!string.IsNullOrEmpty(choice.LastHint),"Sol close request must show unsupported and retain its active tier");
 choice.Select("deepseek-v4.1-flash");choice.Thinking(false);Check(!ServerConfig.GetThinkingModeEnabled(),"DeepSeek thinking off was blocked");choice.Thinking(true);Check(ServerConfig.GetThinkingModeEnabled()&&ServerConfig.GetReasoningProfile()=="auto","manual opt-in must select adaptive, never force max");
 choice.Select("auto");choice.Thinking(false);Check(!ServerConfig.GetThinkingModeEnabled(),"Smart capability was hardcoded to Sol");
 ServerConfig.SetDefaultModel("deepseek-v4.1-flash");choice.Select("gpt-6.2-sol");Check(ServerConfig.GetDefaultModel()=="deepseek-v4.1-flash","browsing a restored session overwrote last explicit preference");
 choice.Select("research");Check(choice.Model=="auto","restored preference silently enabled unconfirmed research");
 Check(Probe.Display("auto")==Probe.Display(null),"smart model fallback must remain stable");
 foreach(var id in new[]{"gpt-6.2-sol","gpt-6.2-astra","deepseek-v4.1-flash","custom:qa"}){string display=Probe.Display(id);var p=new Probe();p.Show(id);Check(!string.IsNullOrEmpty(display),"model label missing");Check(p.ModelSelectorFlyout.Text.EndsWith(display),"submenu label loses selected model");Check(ToolTipService.Last.EndsWith(display),"attach tooltip loses selected model");}
 Check(Probe.Display("custom:qa")=="QA custom model","custom display name must survive");
 Console.WriteLine("PASS: "+checks+" exact production model/display/persisted choice/low default/adaptive/Sol capability assertions (not native visual acceptance)");return 0;
 }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
"@
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work=Join-Path $env:TEMP ('cxrai-model-policy-'+[guid]::NewGuid().ToString('N'));[void][IO.Directory]::CreateDirectory($work)
function Execute-Policy([string]$name,[string]$body,[bool]$expected){
 $path=Join-Path $work ($name+'.cs');$exe=Join-Path $work ($name+'.exe');[IO.File]::WriteAllText($path,$body,[Text.UTF8Encoding]::new($false))
 & $csc /nologo /target:exe "/out:$exe" $path (Join-Path $PSScriptRoot 'UiTextTestDouble.cs')
 if($LASTEXITCODE){throw "Model policy extraction failed: $name"}
 try{$ErrorActionPreference='Continue';$output=& $exe 2>&1;$code=$LASTEXITCODE}finally{$ErrorActionPreference='Stop'}
 if(($code -eq 0) -ne $expected){throw "Model policy case failed: $name $output"}
 if($expected){$output}else{"PASS: caught model policy mutation $name"}
}
Execute-Policy 'production' $driver $true
if($VerifyMutations){foreach($m in @(
 @('wrong-default-profile',': RuntimeModelCatalog.SmartEffort;',': "max";'),
 @('thinking-default-on','?? false;','?? true;'),
 @('lost-adaptive','case "adaptive": return "auto";','case "adaptive": return "max";'),
 @('wrong-slider-default','default: return 0;','default: return 4;'),
 @('missing-max-tier','default: return "max";','default: return "auto";'),
 @('lost-custom-name','return customApi.DisplayName;','return "custom";')
)){$changed=$driver.Replace($m[1],$m[2]);if($changed -ceq $driver){throw "Model mutation anchor missing: $($m[0])"};Execute-Policy $m[0] $changed $false}}
