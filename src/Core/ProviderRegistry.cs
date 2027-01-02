// 拾档 · ShiDang — Core 模块：Provider 注册表
// Day 2 架构基线：把 /api/video/providers 里写死的三份匿名对象提成单一事实来源。
// 现状：注册表只承担「能力声明 + 端点序列化」，不接管平台识别与抓取（那两步仍在
// VideoLinks / VideoMeta，Day 5 的 Provider 插件体系再把它们收进来）。
// 行为约束：对外 JSON 形状必须与迁移前完全一致（id / name / capabilities 八个布尔），
// 否则 ui.html 与审计、测试的既有断言会失配。
using System.Collections.Generic;

namespace ShiDang
{
    internal sealed class ProviderCapabilities
    {
        public bool PublicSearch;
        public bool Oauth;
        public bool BrowserImport;
        public bool Metadata;
        public bool Captions;
        public bool Thumbnail;
        public bool HistoricalArchive;
        public bool MediaAcquisition;

        public Dictionary<string, object> ToJson()
        {
            return new Dictionary<string, object>
            {
                { "publicSearch", PublicSearch },
                { "oauth", Oauth },
                { "browserImport", BrowserImport },
                { "metadata", Metadata },
                { "captions", Captions },
                { "thumbnail", Thumbnail },
                { "historicalArchive", HistoricalArchive },
                { "mediaAcquisition", MediaAcquisition }
            };
        }
    }

    internal sealed class ProviderDescriptor
    {
        // id 是跨模块的稳定标识：平台识别（VideoLinks.TryParse）产出的 platform 与它同一取值空间
        public string Id;
        public string Name;
        // 模块归属：video = 视频考古数据源；link = 通用链接导入通道。
        // 不进 JSON 输出（保持旧契约），供后续路由与前端分组按需使用。
        public string Kind;
        public ProviderCapabilities Capabilities;

        public Dictionary<string, object> ToJson()
        {
            return new Dictionary<string, object>
            {
                { "id", Id },
                { "name", Name },
                { "capabilities", Capabilities.ToJson() }
            };
        }
    }

    internal static class ProviderRegistry
    {
        // 顺序即端点返回顺序，勿随意调整（测试与前端按序渲染）
        static readonly List<ProviderDescriptor> Items = new List<ProviderDescriptor>
        {
            new ProviderDescriptor
            {
                Id = "internetarchive", Name = "Internet Archive", Kind = "video",
                Capabilities = new ProviderCapabilities
                {
                    PublicSearch = true, Oauth = false, BrowserImport = false, Metadata = true,
                    Captions = false, Thumbnail = true, HistoricalArchive = true, MediaAcquisition = true
                }
            },
            new ProviderDescriptor
            {
                Id = "cctv", Name = "央视网节目库（CCTV.com）", Kind = "video",
                Capabilities = new ProviderCapabilities
                {
                    PublicSearch = true, Oauth = false, BrowserImport = true, Metadata = true,
                    Captions = false, Thumbnail = true, HistoricalArchive = false, MediaAcquisition = false
                }
            },
            new ProviderDescriptor
            {
                Id = "linkimport", Name = "链接导入", Kind = "link",
                Capabilities = new ProviderCapabilities
                {
                    PublicSearch = false, Oauth = false, BrowserImport = true, Metadata = true,
                    Captions = false, Thumbnail = true, HistoricalArchive = true, MediaAcquisition = false
                }
            }
        };

        public static IReadOnlyList<ProviderDescriptor> All { get { return Items; } }

        public static ProviderDescriptor Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var p in Items)
                if (p.Id == id) return p;
            return null;
        }

        public static List<Dictionary<string, object>> ToJsonList()
        {
            var list = new List<Dictionary<string, object>>(Items.Count);
            foreach (var p in Items) list.Add(p.ToJson());
            return list;
        }
    }
}
