using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CX_RAI.Views;

namespace CX_RAI.Services
{
    public sealed class SettingsSearchResult
    {
        internal SettingsSearchResult(
            string name,
            string categoryKey,
            string categoryName,
            string iconGlyph,
            Type pageType,
            string searchText)
        {
            Name = UiText.T(name);
            CategoryKey = categoryKey;
            CategoryName = UiText.T(categoryName);
            IconGlyph = iconGlyph;
            PageType = pageType;
            SearchText = searchText;
        }

        public string Name { get; }
        public string CategoryName { get; }
        public string IconGlyph { get; }
        public Type PageType { get; }

        internal string CategoryKey { get; }
        internal string SearchText { get; }
    }

    internal sealed class SettingsSearchDefinition
    {
        public SettingsSearchDefinition(
            string name,
            string categoryKey,
            Type pageType,
            params string[] searchTerms)
        {
            Name = name;
            CategoryKey = categoryKey;
            PageType = pageType;
            SearchTerms = searchTerms ?? new string[0];
        }

        public string Name { get; }
        public string CategoryKey { get; }
        public Type PageType { get; }
        public string[] SearchTerms { get; }
    }

    internal static class SettingsSearchService
    {
        private static readonly ObservableCollection<SettingsSearchDefinition> _registeredSettings =
            new ObservableCollection<SettingsSearchDefinition>();
        private static IReadOnlyList<SettingsSearchResult> _index =
            new List<SettingsSearchResult>();
        private static bool _isRegisteringDefaults;

        static SettingsSearchService()
        {
            _registeredSettings.CollectionChanged += RegisteredSettings_CollectionChanged;
            _isRegisteringDefaults = true;
            RegisterDefaultSettings();
            _isRegisteringDefaults = false;
            RebuildIndex();
        }

        public static void RegisterSetting(
            string name,
            string categoryKey,
            Type pageType,
            params string[] searchTerms)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(categoryKey) || pageType == null)
                return;

            _registeredSettings.Add(new SettingsSearchDefinition(name, categoryKey, pageType, searchTerms));
        }

        public static void RebuildIndex()
        {
            var rebuiltIndex = new List<SettingsSearchResult>();
            foreach (SettingsSearchDefinition definition in _registeredSettings)
            {
                SettingsCategoryDefinition category = SettingsPageNavigation.GetCategory(definition.CategoryKey);
                if (category == null)
                    continue;

                string searchText = definition.Name + " " + category.Name + " " + category.Description;
                searchText += " " + UiText.T(definition.Name);
                foreach (string searchTerm in definition.SearchTerms)
                {
                    if (!string.IsNullOrWhiteSpace(searchTerm))
                        searchText += " " + searchTerm;
                }

                rebuiltIndex.Add(new SettingsSearchResult(
                    definition.Name,
                    category.Key,
                    category.Name,
                    category.IconGlyph,
                    definition.PageType,
                    searchText));
            }

            _index = rebuiltIndex;
        }

        public static IReadOnlyList<SettingsSearchResult> Search(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return new List<SettingsSearchResult>();

            string[] terms = query.Trim().Split(
                new[] { ' ', '\t', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries);
            var matches = new List<SearchMatch>();

            foreach (SettingsSearchResult result in _index)
            {
                if (!SettingsPageNavigation.IsCategoryVisible(result.CategoryKey))
                    continue;

                int score = 0;
                bool matchesAllTerms = true;
                foreach (string term in terms)
                {
                    int nameIndex = result.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                    int textIndex = result.SearchText.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                    if (nameIndex < 0 && textIndex < 0)
                    {
                        matchesAllTerms = false;
                        break;
                    }

                    score += nameIndex >= 0 ? 100 : 10;
                    if (nameIndex == 0)
                        score += 25;
                }

                if (matchesAllTerms)
                    matches.Add(new SearchMatch(result, score));
            }

            matches.Sort((left, right) => right.Score.CompareTo(left.Score));
            var results = new List<SettingsSearchResult>(matches.Count);
            foreach (SearchMatch match in matches)
                results.Add(match.Result);
            return results;
        }

        private static void RegisteredSettings_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (!_isRegisteringDefaults)
                RebuildIndex();
        }

        private static void RegisterDefaultSettings()
        {
            RegisterCategoryResults();
            RegisterSetting("管理员面板", "server", typeof(SettingsServerPage), "admin", "administrator", "模型管理");
            RegisterSetting("界面语言", "general", typeof(SettingsGeneralPage), "language", "English", "Chinese", "system", "英文", "语言");

            RegisterSetting("启动时打开", "general", typeof(SettingsGeneralPage), "启动", "新对话", "上一次离开的对话", "主页");
            RegisterSetting("自动导入 CRF 文件", "general", typeof(SettingsGeneralPage), "资源管理器", "第三方模型", "本地对话");
            RegisterSetting("默认模型", "general", typeof(SettingsGeneralPage), "智能模型", "快速", "推理", "研究", "GPT", "Sol", "Luna", "Astra", "DeepSeek", "视觉", "256k", "自动压缩", "额度");
            RegisterSetting("思考档位", "general", typeof(SettingsGeneralPage), "推理", "低", "中", "高", "max", "自适应", "自动");
            RegisterSetting("聊天内容文字大小", "general", typeof(SettingsGeneralPage), "字体", "文字大小");
            RegisterSetting("按 Enter 发送消息", "general", typeof(SettingsGeneralPage), "Enter", "Shift", "Ctrl", "换行");
            RegisterSetting("历史消息数量", "general", typeof(SettingsGeneralPage), "上下文", "最近消息", "完整历史");
            RegisterSetting("14393 兼容模式", "general", typeof(SettingsGeneralPage), "Windows 10", "兼容");
            RegisterSetting("侧边栏菜单字体", "general", typeof(SettingsGeneralPage), "汉堡菜单", "字体大小");
            RegisterSetting("文件夹对话展开高度", "general", typeof(SettingsGeneralPage), "侧边栏", "文件夹", "高度");
            RegisterSetting("未分类对话展开高度", "general", typeof(SettingsGeneralPage), "官方", "未分类", "高度");
            RegisterSetting("置顶对话展开高度", "general", typeof(SettingsGeneralPage), "置顶", "高度");
            RegisterSetting("文件夹命名方式", "general", typeof(SettingsGeneralPage), "弹窗式", "内联式", "重命名");

            RegisterSetting("导入 CRF 文件", "custom-api", typeof(SettingsCustomApiPage), "导入对话");
            RegisterSetting("对话内容保存本地", "custom-api", typeof(SettingsCustomApiPage), "第三方模型", "本地");
            RegisterSetting("新增 API", "custom-api", typeof(SettingsCustomApiPage), "自定义", "提供商");
            RegisterSetting("显示名称", "custom-api", typeof(SettingsCustomApiPage), "模型名称");
            RegisterSetting("API 模型 ID", "custom-api", typeof(SettingsCustomApiPage), "模型", "Model ID");
            RegisterSetting("API URL", "custom-api", typeof(SettingsCustomApiPage), "地址", "接口");
            RegisterSetting("API Key", "custom-api", typeof(SettingsCustomApiPage), "密钥");
            RegisterSetting("保存 API", "custom-api", typeof(SettingsCustomApiPage), "保存配置");
            RegisterSetting("删除 API", "custom-api", typeof(SettingsCustomApiPage), "删除");

            RegisterSetting("界面风格", "personalization", typeof(SettingsPersonalizationPage), "MDL2", "Windows 10", "Windows 11", "外观", "重启", "Interface style");
            RegisterSetting("显示模式", "personalization", typeof(SettingsPersonalizationPage), "深色", "浅色", "跟随系统", "主题");
            RegisterSetting("材质", "personalization", typeof(SettingsPersonalizationPage), "模糊", "云母", "亚克力", "原生模糊", "高斯模糊", "关闭", "菜单", "Blur", "Mica", "Acrylic", "Gaussian");
            RegisterSetting("触摸与悬停光晕", "personalization", typeof(SettingsPersonalizationPage), "探照灯", "边框", "边缘高光", "触摸", "悬停", "PointLight", "Edge Reveal", "Glow", "Hover", "Touch");
            RegisterSetting("模糊程度", "personalization", typeof(SettingsPersonalizationPage), "背景", "材质", "实时", "窗口", "壁纸", "高斯", "动态壁纸", "Blur", "Backdrop");
            RegisterSetting("透明度", "personalization", typeof(SettingsPersonalizationPage), "背景", "材质", "Transparency");
            RegisterSetting("压暗度", "personalization", typeof(SettingsPersonalizationPage), "背景", "材质", "Dimming");
            RegisterSetting("在以下区域显示背景图片", "personalization", typeof(SettingsPersonalizationPage), "侧边栏", "标题栏", "背景");
            RegisterSetting("强调色", "personalization", typeof(SettingsPersonalizationPage), "主题色", "颜色", "跟随系统");
            RegisterSetting("自定义强调色", "personalization", typeof(SettingsPersonalizationPage), "取色器", "常用色块", "颜色");
            if (DeviceCompatibilityService.IsWindowsMobile)
                RegisterSetting("状态栏颜色", "personalization", typeof(SettingsPersonalizationPage), "Windows Phone", "Windows Mobile", "顶部栏");
            RegisterSetting("界面背景", "personalization", typeof(SettingsPersonalizationPage), "图片", "背景");
            RegisterSetting("背景图片", "personalization", typeof(SettingsPersonalizationPage), "本机", "图片", "背景");
            RegisterSetting("背景亮度", "personalization", typeof(SettingsPersonalizationPage), "亮度", "图片", "背景", "Brightness");
            RegisterSetting("背景图片模糊度", "personalization", typeof(SettingsPersonalizationPage), "模糊", "图片", "背景", "Blur");

            RegisterSetting("启用长期记忆", "memory", typeof(SettingsMemoryPage), "RAI 记忆", "记住", "个人信息", "偏好");
            RegisterSetting("添加记忆", "memory", typeof(SettingsMemoryPage), "长期记住", "批量", "500", "Batch");
            RegisterSetting("记忆备份", "memory", typeof(SettingsMemoryPage), "版本", "历史", "快照", "Backup", "Versions");
            RegisterSetting("删除所选记忆", "memory", typeof(SettingsMemoryPage), "批量", "500", "删除", "Batch", "Delete");
            RegisterSetting("清空记忆", "memory", typeof(SettingsMemoryPage), "删除记忆");

            RegisterSetting("修改用户名", "account", typeof(SettingsAccountPage), "用户名");
            RegisterSetting("更换头像", "account", typeof(SettingsAccountPage), "头像");
            RegisterSetting("会员与点数", "account", typeof(SettingsAccountPage), "会员", "点数");
            RegisterSetting("点数兑换会员", "account", typeof(SettingsAccountPage), "兑换", "Pro", "MAX");
            RegisterSetting("登录设备管理", "account", typeof(SettingsDevicesPage), "设备", "安全");
            RegisterSetting("自动登录", "account", typeof(SettingsAccountPage), "下次启动");
            RegisterSetting("退出登录", "account", typeof(SettingsAccountPage), "登出");
            RegisterSetting("刷新登录设备", "account", typeof(SettingsDevicesPage), "刷新");
            RegisterSetting("登出所有设备", "account", typeof(SettingsDevicesPage), "全部设备", "安全");

            RegisterSetting("应用运行期间收到回复时显示 Windows 通知", "notifications", typeof(SettingsNotificationsPage), "回复", "通知");
            RegisterSetting("RAI 回复未查看时在菜单显示红点", "notifications", typeof(SettingsNotificationsPage), "未读", "红点", "菜单");
            RegisterSetting("Image 2 图片下载完成后显示 Windows 通知", "notifications", typeof(SettingsNotificationsPage), "图片", "下载");
            RegisterSetting("AI 请求工具授权时显示 Windows 通知", "notifications", typeof(SettingsNotificationsPage), "工具", "授权");
            RegisterSetting("文件生成或修改完成时显示 Windows 通知", "notifications", typeof(SettingsNotificationsPage), "文件", "生成", "修改");
            RegisterSetting("辅助程序报错时显示 Windows 通知", "notifications", typeof(SettingsNotificationsPage), "helper", "本地程序", "失败", "错误");

            RegisterSetting("开机自启", "desktop", typeof(SettingsDesktopPage), "后台", "系统托盘");
            RegisterSetting("始终以管理员模式运行辅助程序", "desktop", typeof(SettingsDesktopPage), "管理员", "辅助程序", "权限");
            RegisterSetting("划词解释", "desktop", typeof(SettingsDesktopPage), "选择文本", "解释");
            RegisterSetting("划词翻译", "desktop", typeof(SettingsDesktopPage), "选择文本", "翻译");
            RegisterSetting("启用桌面宠物", "desktop", typeof(SettingsDesktopPage), "MasterTea", "隐藏", "宠物");
            RegisterSetting("桌宠外观", "desktop", typeof(SettingsDesktopPage), "摄影师茶", "团子茶", "传统像素茶", "夏日茶", "夏日装", "桌面宠物", "pet appearance", "classic pixel", "summer tea");
            RegisterSetting("宠物大小", "desktop", typeof(SettingsDesktopPage), "小", "中", "大");
            RegisterSetting("始终置顶", "desktop", typeof(SettingsDesktopPage), "悬浮", "窗口");
            RegisterSetting("动态效果", "desktop", typeof(SettingsDesktopPage), "动画", "表情");
            RegisterSetting("点击宠物", "desktop", typeof(SettingsDesktopPage), "主界面", "新建对话", "小窗口");
            RegisterSetting("闲话频率", "desktop", typeof(SettingsDesktopPage), "本地", "AI", "聊天");
            RegisterSetting("气泡样式", "desktop", typeof(SettingsDesktopPage), "圆角", "方角");

            RegisterSetting("文字消息缓存", "storage", typeof(SettingsStoragePage), "历史对话", "本机");
            RegisterSetting("清除文字消息缓存", "storage", typeof(SettingsStoragePage), "删除缓存");
            RegisterSetting("第三方模型对话缓存", "storage", typeof(SettingsStoragePage), "自定义 API", "本地");
            RegisterSetting("清除第三方模型对话缓存", "storage", typeof(SettingsStoragePage), "删除缓存");
            RegisterSetting("图片缓存", "storage", typeof(SettingsStoragePage), "生成图片", "下载");
            RegisterSetting("清除图片缓存", "storage", typeof(SettingsStoragePage), "删除缓存");

            RegisterSetting("服务器地址", "server", typeof(SettingsServerPage), "URL", "连接");
            RegisterSetting("模型请求诊断", "server", typeof(SettingsServerPage), "缓存率", "缓存命中", "token", "输入", "输出", "usage", "调试", "首字", "延迟");
            RegisterSetting("流式 usage", "server", typeof(SettingsServerPage), "include_usage", "token", "自定义 API", "缓存");
            RegisterSetting("保存服务器地址", "server", typeof(SettingsServerPage), "切换服务器");
            RegisterSetting("线路自动择优", "server", typeof(SettingsServerPage), "延迟", "线路", "自动切换");
            RegisterSetting("手动选择线路", "server", typeof(SettingsServerPage), "线路");
            RegisterSetting("恢复自动", "server", typeof(SettingsServerPage), "自动");
            RegisterSetting("临时 CRF 签名服务器", "server", typeof(SettingsServerPage), "开发调试", "签名");
            RegisterSetting("使用临时签名服务器", "server", typeof(SettingsServerPage), "临时", "服务器");
            RegisterSetting("临时签名服务器地址", "server", typeof(SettingsServerPage), "URL", "地址");
            RegisterSetting("保存临时签名服务器", "server", typeof(SettingsServerPage), "保存", "开发调试");
            RegisterSetting("桌宠调试", "server", typeof(SettingsServerPage), "桌面宠物", "冒泡");
            RegisterSetting("现在让宠物冒泡（本地）", "server", typeof(SettingsServerPage), "闲话");
            RegisterSetting("现在让宠物冒泡（AI）", "server", typeof(SettingsServerPage), "闲话");

            RegisterSetting("更新源", "about", typeof(SettingsAboutPage), "Github", "OneDrive");
            RegisterSetting("First Light", "about", typeof(SettingsAboutPage), "重播首次引导", "首次引導", "重播初次導覽", "新手入门教程", "新手入門教學", "onboarding", "replay guide", "tutorial", "getting started");
            RegisterSetting("自动检查并更新", "about", typeof(SettingsAboutPage), "自动更新", "退出更新", "关闭窗口更新", "Github", "OneDrive");
            RegisterSetting("检查更新", "about", typeof(SettingsAboutPage), "版本", "升级");
            RegisterSetting("设置备份", "about", typeof(SettingsAboutPage), "导出", "导入", "API Key");
            RegisterSetting("导出设置", "about", typeof(SettingsAboutPage), "备份");
            RegisterSetting("导入设置", "about", typeof(SettingsAboutPage), "备份");
        }

        private static void RegisterCategoryResults()
        {
            foreach (SettingsCategoryDefinition category in SettingsPageNavigation.Categories)
            {
                RegisterSetting(category.Name, category.Key, category.PageType, category.Description);
            }
        }

        private sealed class SearchMatch
        {
            public SearchMatch(SettingsSearchResult result, int score)
            {
                Result = result;
                Score = score;
            }

            public SettingsSearchResult Result { get; }
            public int Score { get; }
        }
    }
}
