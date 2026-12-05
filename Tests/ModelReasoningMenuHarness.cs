using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using CX_RAI.Models;
using CX_RAI.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
namespace Windows.UI.Xaml { public class RoutedEventArgs : EventArgs {} public class FrameworkElement { public object Tag; } }
namespace Windows.UI.Xaml.Controls {
 public class MenuFlyoutItemBase : FrameworkElement { public bool IsEnabled=true; }
 public class MenuFlyoutSubItem : MenuFlyoutItemBase { public string Text; public List<MenuFlyoutItemBase> Items=new List<MenuFlyoutItemBase>(); }
 public class ToggleMenuFlyoutItem : MenuFlyoutItemBase { public string Text; public bool IsChecked; public event EventHandler<RoutedEventArgs> Click; public void Pick(){Click?.Invoke(this,new RoutedEventArgs());} }
}
namespace CX_RAI.Models {
 static class ServerConfig {
  public static bool Thinking; public static string Profile="auto";
  public static bool GetThinkingModeEnabled()=>Thinking;
  public static string GetReasoningProfile()=>Profile;
  public static void SetReasoningProfile(string profile){Profile=profile;}
  public static string GetServerUrl()=>"https://unit.example";
 }
 static class CustomApiConfig { public static bool IsCustomModelId(string id)=>(id??"").StartsWith("custom:"); public static bool HasValidConfiguration(string id)=>id=="custom:qa"; }
}
namespace CX_RAI.Services { static class UiText {public static string Get(string a,string b,string c)=>a;} }
class Probe {
 string _selectedModel="auto"; bool _isCustomLocalChat;
 /*PRODUCTION_MODEL_REASONING_METHODS*/
 void ApplyThinkingSelection(bool value){ServerConfig.Thinking=value;}
 void SetThinkingModeToggle(bool value){}
 void SynchronizeAttachMenuState(){}
 void UpdateDesktopModelMenuSelection(){}
 void ModelItem_Click(object sender,RoutedEventArgs e){var choice=((FrameworkElement)sender).Tag as ModelReasoningChoice;if(choice!=null&&IsModelReasoningChoiceSupported(choice)){_selectedModel=choice.Model;ApplyModelReasoningChoice(choice);}}
 public MenuFlyoutSubItem Menu(string model){var menu=CreateModelReasoningMenu(model,model);UpdateModelReasoningChecks(menu);return menu;}
 public void Local(bool value){_isCustomLocalChat=value;}
 public string Model=>_selectedModel;
}
class Program {
 static int checks;
 static void Check(bool ok,string message){checks++;if(!ok)throw new Exception(message);}
 static List<ToggleMenuFlyoutItem> Tiers(MenuFlyoutSubItem menu)=>menu.Items.Cast<ToggleMenuFlyoutItem>().ToList();
 static int Main(){try{
  var probe=new Probe();var initial=probe.Menu("auto");
  Check(initial is MenuFlyoutSubItem&&Tiers(initial).Count==7,"Smart model must expose a native submenu with Luna off plus supported tiers");
  Check(Tiers(initial).Single(t=>t.IsChecked).Text=="关闭思考"&&!ServerConfig.Thinking,"Opening the model menu changed the default off preference");
  foreach(var id in new[]{"gpt-6.2-sol","gpt-6.2-astra"})Check(Tiers(probe.Menu(id)).All(t=>t.Text!="关闭思考"),"Reasoning-only model exposed unsupported off");
  Check(Tiers(probe.Menu("deepseek-v4.1-flash")).Select(t=>t.Text).SequenceEqual(new[]{"关闭思考","自适应","high","max"}),"DeepSeek exposed an unsupported reasoning tier");
  var luna=probe.Menu("gpt-6-luna");Tiers(luna).Single(t=>t.Text=="high").Pick();
  Check(probe.Model=="gpt-6-luna"&&ServerConfig.Thinking&&ServerConfig.Profile=="high","One native leaf pick must select both model and effort");
  Check(Tiers(probe.Menu("gpt-6-luna")).Single(t=>t.IsChecked).Text=="high","Reopening lost the active effort check");
  Check(!Tiers(probe.Menu("gpt-6.2-sol")).Any(t=>t.IsChecked),"An unselected model inherited the selected model's checkmark");
  Tiers(probe.Menu("gpt-6-luna")).Single(t=>t.Text=="关闭思考").Pick();
  Check(!ServerConfig.Thinking&&ServerConfig.Profile=="high","Off must preserve the saved enabled-thinking tier");
  Tiers(probe.Menu("gpt-6.2-sol")).Single(t=>t.Text=="自适应").Pick();
  Check(probe.Model=="gpt-6.2-sol"&&ServerConfig.Thinking&&ServerConfig.Profile=="auto","Switching from Luna off to Sol adaptive lost the model or tier");
  var stale=probe.Menu("gpt-6-luna");RuntimeModelCatalog.Apply(JObject.Parse("{'disabledModels':['gpt-6-luna']}"));Tiers(stale).First().Pick();
  Check(probe.Model=="gpt-6.2-sol"&&ServerConfig.Thinking,"An open stale menu bypassed administrator disable");
  RuntimeModelCatalog.Apply(JObject.Parse("{'models':[{'id':'plain','supportsThinking':false,'canDisableThinking':true}]}"));
  Check(Tiers(probe.Menu("plain")).Select(t=>t.Text).SequenceEqual(new[]{"关闭思考"}),"A model without reasoning exposed fabricated tiers");
  probe.Local(true);Check(!probe.Menu("plain").IsEnabled&&probe.Menu("custom:qa").IsEnabled,"Local custom conversations crossed the endpoint privacy boundary");
  var custom=probe.Menu("custom:qa");Check(Tiers(custom).Count==1&&Tiers(custom).Single().Text=="API 默认","Imported API without capabilities advertised unsupported reasoning tiers");
  Tiers(custom).Single().Pick();Check(probe.Model=="custom:qa"&&ServerConfig.Thinking&&ServerConfig.Profile=="auto","API default selection rewrote the saved official reasoning preference");
  Check(!probe.Menu("custom:removed").IsEnabled,"Removed custom API retained an enabled model entry");
  Console.WriteLine("PASS: "+checks+" production model-submenu capability, native check state and explicit selection assertions; native transitions require Windows acceptance");return 0;
 }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
}
