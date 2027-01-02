// 拾档 · 视频考古子系统（批次 1）
//  - SQLite 视频库（系统 winsqlite3.dll，零第三方依赖）：Videos / VideoAvailability / Assets / Evidence
//  - 链接导入（YouTube / Vimeo / Bilibili 公开 oEmbed/接口，其余平台仅记录 URL）
//  - 可用性检查（保守分级：只把明确的接口信号当作删除/私密证据）
//  - /api/video/* 端点

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ShiDang
{
    // CCTV 官网「栏目大全」数据源：api.cntv.cn/lanmu/columnSearch（350 个官方栏目）
    // 频道 / 分类 / 首字母三维筛选与官网一致；拾档额外提供栏目名搜索、最新一期一键导入与历史检索
    internal static class CctvCatalog
    {
        public static readonly string[] Channels = new[]
        {
            "EPGC1386744804340101|CCTV-1 综合", "EPGC1386744804340102|CCTV-2 财经",
            "EPGC1386744804340103|CCTV-3 综艺", "EPGC1386744804340104|CCTV-4 中文国际",
            "EPGC1386744804340107|CCTV-5 体育", "EPGC1386744804340108|CCTV-6 电影",
            "EPGC1386744804340109|CCTV-7 国防军事", "EPGC1386744804340110|CCTV-8 电视剧",
            "EPGC1386744804340112|CCTV-9 纪录", "EPGC1386744804340113|CCTV-10 科教",
            "EPGC1386744804340114|CCTV-11 戏曲", "EPGC1386744804340115|CCTV-12 社会与法",
            "EPGC1386744804340116|CCTV-13 新闻", "EPGC1386744804340117|CCTV-14 少儿",
            "EPGC1386744804340118|CCTV-15 音乐", "EPGC1634630207058998|CCTV-16 奥林匹克",
            "EPGC1563932742616872|CCTV-17 农业农村"
        };
        public static readonly string[] Categories = new[]
        {
            "新闻", "体育", "综艺", "健康", "生活", "科教", "经济", "农业", "法治",
            "军事", "少儿", "动画", "纪实", "戏曲", "音乐", "电影电视剧"
        };

        static readonly object Gate = new object();
        static string CacheKey = "";
        static string CacheBody = "";
        static DateTime CacheAt = DateTime.MinValue;

        public static string Fetch(string letter, string category, string channel, int page, int n)
        {
            var key = letter + "|" + category + "|" + channel + "|" + page + "|" + n;
            lock (Gate)
            {
                if (CacheKey == key && (DateTime.Now - CacheAt).TotalMinutes < 30) return CacheBody;
            }
            var url = "https://api.cntv.cn/lanmu/columnSearch?fl=" + Uri.EscapeDataString(letter ?? "")
                + "&fc=" + Uri.EscapeDataString(category ?? "")
                + "&cid=" + Uri.EscapeDataString(channel ?? "")
                + "&p=" + page.ToString(CultureInfo.InvariantCulture)
                + "&n=" + n.ToString(CultureInfo.InvariantCulture)
                + "&serviceId=tvcctv&t=json";
            var raw = VideoMeta.HttpGet(url, 20000);
            var parts = raw.Split(new[] { '|' }, 2);
            if (parts[0] != "200") return "ERR|" + (parts.Length > 1 ? parts[1] : parts[0]);
            lock (Gate) { CacheKey = key; CacheBody = parts[1]; CacheAt = DateTime.Now; }
            return parts[1];
        }

        public static List<Dictionary<string, object>> Parse(string json, out int numFound)
        {
            numFound = 0;
            var result = new List<Dictionary<string, object>>();
            var root = Json.Obj(json);
            if (root == null) return result;
            var resp = Json.D(root, "response");
            if (resp == null) return result;
            numFound = Json.I(resp, "numFound");
            var docs = Json.A(resp, "docs");
            if (docs == null) return result;
            foreach (var o in docs)
            {
                var d = Json.D(o);
                if (d == null) continue;
                var last = Json.D(d, "lastVIDE");
                result.Add(new Dictionary<string, object>
                {
                    { "columnId", Json.S(d, "column_id") },
                    { "name", Json.S(d, "column_name") },
                    { "channel", Json.S(d, "channel_name") },
                    { "playdate", Json.S(d, "column_playdate") },
                    { "logo", Json.S(d, "column_logo") },
                    { "website", Json.S(d, "column_website") },
                    { "brief", Json.S(d, "column_brief") },
                    { "firstClass", Json.S(d, "column_firstclass") },
                    { "secondClass", Json.S(d, "column_secondclass") },
                    { "lastVideoUrl", last == null ? "" : Json.S(last, "videoUrl") },
                    { "lastVideoTitle", last == null ? "" : Json.S(last, "videoTitle") },
                    { "lastVideoImage", last == null ? "" : Json.S(last, "videoImage") },
                    { "lastVideoTime", last == null ? "" : Json.S(last, "videoTime") }
                });
            }
            return result;
        }
    }

    // 失传媒体中文维基（lostmedia.wikidot.com）联动：
    // 首选公开全文检索 API（wikit.unitreaty.org，data.lostmedia.cn 的搜索后端；支持正文/标签/作者/日期），
    // 失败则降级为官方 sitemap.xml（3761 URL / 2595 条目）+ 站内资讯页中文标题↔slug 映射，零凭据
    internal static class LostMediaWiki
    {
        const string Base = "https://lostmedia.wikidot.com/";
        const string SearchApi = "https://wikit.unitreaty.org/wikidot/search";
        const string DefaultTags = "-admin -component -template -工房";
        static readonly object Gate = new object();
        // 快照式发布（AUD-003）：被替换后旧字典/列表不再修改，读方拿引用即可安全遍历
        static volatile Dictionary<string, string> Titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static volatile List<Dictionary<string, object>> Entries = new List<Dictionary<string, object>>();
        static DateTime IndexAt = DateTime.MinValue;
        static bool _indexing;   // 仅 Gate 内读写：已有线程在抓索引
        static string CacheDir;
        static readonly Dictionary<string, CachedBody> MemCache = new Dictionary<string, CachedBody>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, SearchHit> QueryCache = new Dictionary<string, SearchHit>(StringComparer.OrdinalIgnoreCase);
        static List<Dictionary<string, object>> TagGroups;
        static DateTime TagAt = DateTime.MinValue;

        sealed class CachedBody { public string Body; public string LastModified; public string Etag; public DateTime At; }
        sealed class SearchHit { public List<Dictionary<string, object>> Items; public int Total; public string Source; public DateTime At; }

        static readonly Regex SlugOk = new Regex(@"^[a-z0-9][a-z0-9\-_]{0,90}(?::[a-z0-9][a-z0-9\-_]{0,90})?$", RegexOptions.IgnoreCase);
        static readonly Regex LocRx = new Regex(@"<loc>\s*https?://lostmedia\.wikidot\.com/([^<]+?)\s*</loc>(?:\s*<lastmod>([^<]+)</lastmod>)?", RegexOptions.IgnoreCase);
        static readonly Regex LinkRx = new Regex(@"<a[^>]+href=""(?:https?://lostmedia\.wikidot\.com)?/([a-z0-9\-_]+)""[^>]*>([\s\S]*?)</a>", RegexOptions.IgnoreCase);
        static readonly Regex VideoLinkRx = new Regex(@"https?://(?:[a-z0-9\-]+\.)?(?:bilibili\.com/video/|b23\.tv/|youtube\.com/watch|youtu\.be/|archive\.org/details/|v\.qq\.com/x/cover/|cctv\.com/\d{4}/\d{2}/\d{2}/VIDE|cntv\.cn/\d{4}/\d{2}/\d{2}/VIDE)[^\s""<>\]\)]+", RegexOptions.IgnoreCase);
        static readonly Regex TagLinkRx = new Regex(@"page-tags/tag/([^""'#?]+)", RegexOptions.IgnoreCase);
        static readonly Regex StatusRx = new Regex(@"(丢失|部分发现|已发现|发现|来源不明|部分确定|来源确定|存在性待定|不存在|历史性)", RegexOptions.IgnoreCase);
        static readonly Regex EraRx = new Regex(@"(?:19|20)\d{2}\s*(?:[-~～至—]\s*(?:(?:19|20)\d{2})?)?\s*年?", RegexOptions.IgnoreCase);
        static readonly HashSet<string> StatusTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "丢失", "部分发现", "发现", "来源不明", "部分确定", "来源确定", "存在性待定", "不存在", "历史性" };
        static readonly HashSet<string> TypeTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "广告", "动画", "剧集", "电影", "游戏", "音频", "视频", "图像", "文本", "新闻", "漫画", "特摄", "人偶剧", "戏曲曲艺", "相声", "鬼畜", "应用", "其他" };
        static readonly HashSet<string> RegionTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "cn", "jp", "us", "uk", "au", "br", "ca", "de", "es", "fr", "in", "it", "kp", "kr", "my", "ph", "pl", "pt", "ru", "th", "vn" };
        static readonly HashSet<string> OpsTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "admin", "component", "template", "工房", "编辑保护", "总览", "指导", "待处理", "待改进", "起草中", "需更新" };

        public static bool ValidSlug(string s) { return !string.IsNullOrEmpty(s) && SlugOk.IsMatch(s); }

        public static void Init(string dataDir)
        {
            CacheDir = Path.Combine(dataDir ?? ".", "lostmedia-cache");
            try { Directory.CreateDirectory(CacheDir); } catch { }
        }

        internal static string CacheKey(string url)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(url))).Replace("-", "").Substring(0, 24).ToLowerInvariant();
        }

        // 磁盘缓存 + 条件请求：过期后用 If-Modified-Since/If-None-Match 复核，304 零正文传输；
        // 断网或站点超时则降级使用本地缓存，保证离线可读且不重复消耗站点带宽
        static string CachedGet(string url, int timeoutMs, double ttlHours)
        {
            var key = CacheKey(url);
            var bodyPath = CacheDir == null ? null : Path.Combine(CacheDir, key + ".body");
            var metaPath = CacheDir == null ? null : Path.Combine(CacheDir, key + ".meta");
            CachedBody mem;
            lock (Gate) { MemCache.TryGetValue(key, out mem); }
            if (mem != null && (DateTime.Now - mem.At).TotalHours < ttlHours) return mem.Body;
            string diskBody = null, lm = "", etag = "";
            DateTime diskAt = DateTime.MinValue;
            if (bodyPath != null && File.Exists(bodyPath))
            {
                try
                {
                    diskBody = File.ReadAllText(bodyPath, Encoding.UTF8).TrimStart('\uFEFF');
                    if (File.Exists(metaPath))
                    {
                        var lines = File.ReadAllLines(metaPath, Encoding.UTF8);
                        if (lines.Length > 0) lm = lines[0].TrimStart('\uFEFF').Trim();
                        if (lines.Length > 1) etag = lines[1];
                        if (lines.Length > 2) DateTime.TryParse(lines[2], out diskAt);
                    }
                }
                catch { diskBody = null; }
            }
            if (diskBody != null && (DateTime.Now - diskAt).TotalHours < ttlHours)
            {
                lock (Gate) MemCache[key] = new CachedBody { Body = diskBody, LastModified = lm, Etag = etag, At = diskAt };
                return diskBody;
            }
            var raw = VideoMeta.HttpGetConditional(url, timeoutMs, lm, etag, out var nlm, out var netag);
            var p = raw.Split(new[] { '|' }, 2);
            if (p[0] == "304" && diskBody != null)
            {
                try
                {
                    if (bodyPath != null) File.WriteAllText(metaPath, (nlm.Length > 0 ? nlm : lm) + "\n" + (netag.Length > 0 ? netag : etag) + "\n" + DateTime.Now.ToString("o"), Encoding.UTF8);
                }
                catch { }
                lock (Gate) MemCache[key] = new CachedBody { Body = diskBody, LastModified = nlm.Length > 0 ? nlm : lm, Etag = netag.Length > 0 ? netag : etag, At = DateTime.Now };
                return diskBody;
            }
            if (p[0] == "200" && p.Length > 1)
            {
                try
                {
                    if (bodyPath != null)
                    {
                        File.WriteAllText(bodyPath, p[1], new UTF8Encoding(false));
                        File.WriteAllText(metaPath, nlm + "\n" + netag + "\n" + DateTime.Now.ToString("o"), new UTF8Encoding(false));
                    }
                }
                catch { }
                lock (Gate) MemCache[key] = new CachedBody { Body = p[1], LastModified = nlm, Etag = netag, At = DateTime.Now };
                return p[1];
            }
            // 网络异常时用旧缓存兜底，不阻塞用户
            return diskBody ?? ("ERR|" + (p.Length > 1 ? p[1] : p[0]));
        }

        // 标签云导航：一次抓取长期缓存，按状态 / 类型 / 地区 / 题材分组
        public static List<Dictionary<string, object>> Tags()
        {
            lock (Gate)
            {
                if (TagGroups != null && (DateTime.Now - TagAt).TotalHours < 24) return TagGroups;
            }
            var html = CachedGet(Base + "system:page-tags", 20000, 24);
            if (html.StartsWith("ERR|") || html.StartsWith("404|")) return new List<Dictionary<string, object>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal)
            {
                { "状态", new List<string>() }, { "类型", new List<string>() },
                { "地区", new List<string>() }, { "题材", new List<string>() }, { "站务", new List<string>() }
            };
            foreach (Match m in TagLinkRx.Matches(html))
            {
                var tag = System.Net.WebUtility.UrlDecode(m.Groups[1].Value).Trim();
                if (tag.Length == 0 || tag.Contains("#") || !seen.Add(tag)) continue;
                var grp = StatusTags.Contains(tag) ? "状态"
                    : TypeTags.Contains(tag) ? "类型"
                    : RegionTags.Contains(tag) ? "地区"
                    : OpsTags.Contains(tag) ? "站务" : "题材";
                groups[grp].Add(tag);
            }
            var result = new List<Dictionary<string, object>>();
            foreach (var kv in groups)
            {
                kv.Value.Sort(StringComparer.OrdinalIgnoreCase);
                result.Add(new Dictionary<string, object> { { "group", kv.Key }, { "tags", kv.Value } });
            }
            lock (Gate) { TagGroups = result; TagAt = DateTime.Now; }
            return result;
        }

        // 解析条目标题中的状态与年代（中文维基标题体例：“名称”（来源不明的…；2013-2022年））
        internal static void ParseTitleMeta(string title, out string status, out string era, out string bracket)
        {
            status = ""; era = ""; bracket = "";
            var t = title ?? "";
            var start = t.LastIndexOf('（');
            var end = t.LastIndexOf('）');
            if (start >= 0 && end > start)
            {
                bracket = t.Substring(start + 1, end - start - 1).Trim();
                var sm = StatusRx.Match(bracket);
                if (sm.Success) status = sm.Groups[1].Value;
                var em = EraRx.Match(bracket);
                if (em.Success) era = em.Value.Trim();
            }
            if (string.IsNullOrEmpty(status))
            {
                var sm = StatusRx.Match(t);
                if (sm.Success) status = sm.Groups[1].Value;
            }
        }

        static Dictionary<string, object> MakeItem(string slug, string title, string updated, string created,
            string excerpt, string url, object tags, object rating, object comments, object author)
        {
            string status, era, bracket;
            ParseTitleMeta(title, out status, out era, out bracket);
            var item = new Dictionary<string, object>
            {
                { "slug", slug }, { "title", title }, { "hasChineseTitle", true },
                { "updated", updated ?? "" }, { "created", created ?? "" }, { "url", url },
                { "excerpt", StripTags(excerpt ?? "") }, { "source", "fulltext" },
                { "status", status }, { "era", era }, { "bracket", bracket }
            };
            if (tags != null) item["tags"] = tags;
            if (rating != null) item["rating"] = rating;
            if (comments != null) item["comments"] = comments;
            if (author != null) item["author"] = author;
            return item;
        }

        internal static string LinkGroup(string url)
        {
            var u = (url ?? "").ToLowerInvariant();
            if (u.Contains("bilibili.com") || u.Contains("b23.tv")) return "bilibili";
            if (u.Contains("youtube.com") || u.Contains("youtu.be")) return "youtube";
            if (u.Contains("archive.org")) return "archive";
            if (u.Contains("cctv.com") || u.Contains("cntv.cn")) return "cctv";
            if (u.Contains("youku.com") || u.Contains("tudou.com") || u.Contains("iqiyi.com") || u.Contains("v.qq.com")) return "cn_video";
            return "other";
        }

        static string StripTags(string s)
        {
            var t = Regex.Replace(s ?? "", @"<[^>]+>", "");
            t = System.Net.WebUtility.HtmlDecode(t);
            return Regex.Replace(t, @"\s+", " ").Trim();
        }

        static void EnsureIndex(bool force)
        {
            // AUD-003：网络抓取一律在锁外进行，锁内只做「是否需要抓 / 换快照」两件毫秒级的事。
            // 抓取期间 Titles/Entries 仍指向上一份不可变快照，读方不会被阻塞；
            // 发布快照 = 整体替换引用，已发布的字典/列表此后不再修改。
            lock (Gate)
            {
                if (!force && (DateTime.Now - IndexAt).TotalHours < 1 && Entries.Count > 0) return;
                if (_indexing) return;   // 已有线程在抓：本次沿用旧快照直接返回，不排队等网络
                _indexing = true;
            }
            try
            {
                var tmpTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var tmpEntries = new List<Dictionary<string, object>>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // 1) 中文标题索引：站内资讯页的链接文本即条目中文名
                // all:all 与四个字母分卷提供全站中文标题↔slug 映射，大幅提升中文召回
                var infoPages = new[]
                {
                    "all:all", "all:abcdefg", "all:hijklmn", "all:opqrst", "all:uvwxyz",
                    "list:found", "found-list:2027", "found-list:2026", "found-list:2025", "found-list:2024"
                };
                foreach (var pg in infoPages)
                {
                    var raw = VideoMeta.HttpGet(Base + pg, 20000);
                    var p = raw.Split(new[] { '|' }, 2);
                    if (p[0] != "200" || p.Length < 2) continue;
                    foreach (Match m in LinkRx.Matches(p[1]))
                    {
                        var slug = m.Groups[1].Value;
                        var title = StripTags(m.Groups[2].Value);
                        if (!ValidSlug(slug) || title.Length < 2 || title.Length > 120) continue;
                        if (!tmpTitles.ContainsKey(slug)) tmpTitles[slug] = title;
                    }
                }
                // 2) 全站条目清单：sitemap.xml
                var sm = VideoMeta.HttpGet(Base + "sitemap.xml", 30000);
                var sp = sm.Split(new[] { '|' }, 2);
                bool fetched = sp[0] == "200" && sp.Length > 1;
                if (fetched)
                {
                    foreach (Match m in LocRx.Matches(sp[1]))
                    {
                        var slug = m.Groups[1].Value;
                        if (!ValidSlug(slug) || slug.StartsWith("deleted-", StringComparison.OrdinalIgnoreCase)) continue;
                        if (slug.IndexOf(':') >= 0) continue;
                        if (!seen.Add(slug)) continue;
                        string title;
                        tmpEntries.Add(new Dictionary<string, object>
                        {
                            { "slug", slug },
                            { "title", tmpTitles.TryGetValue(slug, out title) ? title : slug },
                            { "hasChineseTitle", tmpTitles.ContainsKey(slug) },
                            { "updated", m.Groups[2].Success ? m.Groups[2].Value : "" },
                            { "url", Base + slug }
                        });
                    }
                }
                lock (Gate)
                {
                    // 只有 sitemap 成功才发布新快照；失败（网络/非 200）保留旧快照，不把好索引清空
                    if (fetched)
                    {
                        Titles = tmpTitles;
                        Entries = tmpEntries;
                        IndexAt = DateTime.Now;
                    }
                }
            }
            finally
            {
                lock (Gate) { _indexing = false; }
            }
        }

        // 全文检索（正文/标题/标签/作者/时间范围），数据源为维基数据库公开搜索服务；
        // 不可用时降级到 sitemap 标题索引。查询结果 10 分钟内复用，减少重复请求
        public static List<Dictionary<string, object>> Search(string q, int page, int pageSize,
            string tags, string author, string dateFrom, string dateTo, out int total, out string source,
            string sort)
        {
            total = 0;
            source = "sitemap";
            var qTag = string.IsNullOrWhiteSpace(tags) ? DefaultTags : (tags.Trim() + " " + DefaultTags);
            var cacheKey = string.Join("\u0001", q ?? "", page, pageSize, qTag, author ?? "", dateFrom ?? "", dateTo ?? "", sort ?? "");
            SearchHit hit;
            lock (Gate) QueryCache.TryGetValue(cacheKey, out hit);
            if (hit != null && (DateTime.Now - hit.At).TotalMinutes < 10)
            {
                total = hit.Total; source = hit.Source;
                return hit.Items;
            }
            var urlBase = SearchApi + "?wiki=lostmedia&q=" + Uri.EscapeDataString(q ?? "")
                + "&author=" + Uri.EscapeDataString(author ?? "")
                + "&tags=" + Uri.EscapeDataString(qTag)
                + "&datefrom=" + Uri.EscapeDataString(dateFrom ?? "")
                + "&dateto=" + Uri.EscapeDataString(dateTo ?? "")
                + "&sort=" + Uri.EscapeDataString(sort ?? "") + "&page=";
            // API 每页 10 条；按前端 pageSize 聚合若干 API 页，保持前端分页不变
            int perPage = Math.Max(1, (int)Math.Ceiling(pageSize / 10.0));
            int apiPage = (page - 1) * perPage + 1;
            var list = new List<Dictionary<string, object>>();
            bool ok = false;
            for (int k = 0; k < perPage && list.Count < pageSize; k++, apiPage++)
            {
                var body = CachedGet(urlBase + apiPage.ToString(CultureInfo.InvariantCulture), 25000, 0.25);
                if (body.StartsWith("ERR|", StringComparison.Ordinal)) break;
                var root = Json.Obj(body);
                var arr = root == null ? null : Json.A(root, "results");
                if (arr == null) break;
                ok = true;
                int t, tp;
                if (int.TryParse(Json.S(root, "total_results"), out t)) total = t;
                bool lastPage = int.TryParse(Json.S(root, "total_pages"), out tp) && apiPage >= tp;
                foreach (var o in arr)
                {
                    var d = Json.D(o);
                    if (d == null) continue;
                    var link = Json.S(d, "url");
                    var slug = link.TrimEnd('/').Split('/').LastOrDefault() ?? "";
                    if (!ValidSlug(slug)) continue;
                    object tv, av, cv, au;
                    d.TryGetValue("tags", out tv);
                    d.TryGetValue("rating", out av);
                    d.TryGetValue("comments", out cv);
                    d.TryGetValue("author", out au);
                    list.Add(MakeItem(slug, Json.S(d, "title"), Json.S(d, "lastmod"), Json.S(d, "created_at"),
                        Json.S(d, "content"), link, tv, av, cv, au));
                }
                if (arr.Length == 0 || lastPage) break;
            }
            if (ok)
            {
                source = "fulltext";
                list = SortItems(list, sort).Take(pageSize).ToList();
                lock (Gate)
                {
                    if (QueryCache.Count > 120) QueryCache.Clear();
                    QueryCache[cacheKey] = new SearchHit { Items = list, Total = total, Source = source, At = DateTime.Now };
                }
                return list;
            }

            // 降级：sitemap 标题索引
            // 降级：sitemap 标题索引（entries 是本次请求看到的不可变快照，后续只读不改）
            EnsureIndex(false);
            var entries = Entries;
            if (!string.IsNullOrWhiteSpace(q))
            {
                var needle = q.Trim();
                entries = entries.Where(e =>
                    e["title"].ToString().IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0
                    || e["slug"].ToString().IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            }
            else entries = entries.OrderByDescending(e => e["updated"].ToString()).ToList();
            total = entries.Count;
            // 降级结果不进查询缓存，避免一次网络抖动把 sitemap 结果粘住 10 分钟
            return entries.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        }

        static List<Dictionary<string, object>> SortItems(List<Dictionary<string, object>> list, string sort)
        {
            if (string.IsNullOrWhiteSpace(sort)) return list;
            if (sort == "created_desc") return list.OrderByDescending(d => Str(d, "created")).ToList();
            if (sort == "updated_desc") return list.OrderByDescending(d => Str(d, "updated")).ToList();
            if (sort == "rating_desc") return list.OrderByDescending(d => Num(d, "rating")).ToList();
            if (sort == "comments_desc") return list.OrderByDescending(d => Num(d, "comments")).ToList();
            return list;
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        static double Num(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return 0;
            double n; return double.TryParse(v.ToString(), out n) ? n : 0;
        }

        // 本地库交叉比对：条目正文链接是否已入拾档视频库（纯本地，零外网流量）
        public static List<Dictionary<string, object>> CrossCheck(List<string> links, VideoStore video)
        {
            var result = new List<Dictionary<string, object>>();
            if (links == null) return result;
            foreach (var u in links)
            {
                string platform, pid, canonical;
                var parsed = VideoLinks.TryParse(u, out platform, out pid, out canonical);
                var rec = parsed && platform != "web" && video != null ? video.FindByPlatform(platform, pid) : null;
                result.Add(new Dictionary<string, object>
                {
                    { "url", u }, { "platform", platform }, { "inLibrary", rec != null },
                    { "videoId", rec == null ? "" : rec.Id },
                    { "title", rec == null ? "" : rec.Title },
                    { "status", rec == null ? "" : rec.Status },
                    { "group", LinkGroup(u) }
                });
            }
            return result;
        }

        public static Dictionary<string, object> Entry(string slug)
        {
            if (!ValidSlug(slug)) return null;
            // 全文 API 可用时不抓 9 个中文标题索引页；仅在索引已加载时复用中文标题
            var html = CachedGet(Base + slug, 25000, 24);
            if (html.StartsWith("ERR|") || html.StartsWith("404|")) return null;
            var tm = Regex.Match(html, @"<title>([\s\S]*?)</title>", RegexOptions.IgnoreCase);
            var title = tm.Success ? StripTags(tm.Groups[1].Value).Replace(" - 失传媒体中文维基", "").Trim() : slug;
            string zh;
            if (Titles.TryGetValue(slug, out zh) && !string.IsNullOrEmpty(zh)) title = zh;
            string status, era, bracket;
            ParseTitleMeta(title, out status, out era, out bracket);
            // 正文起于 main-content，止于讨论区/页脚
            var start = html.IndexOf("id=\"main-content\"", StringComparison.OrdinalIgnoreCase);
            var body = start >= 0 ? html.Substring(start) : html;
            var end = body.IndexOf("id=\"page-options-bottom\"", StringComparison.OrdinalIgnoreCase);
            if (end > 0) body = body.Substring(0, end);
            var plain = StripTags(body);
            var links = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in VideoLinkRx.Matches(body))
            {
                var u = System.Net.WebUtility.HtmlDecode(m.Value).TrimEnd('.', ',', ';', '。', '，');
                if (seen.Add(u)) links.Add(u);
            }
            var groups = new Dictionary<string, List<string>>();
            foreach (var u in links)
            {
                var g = LinkGroup(u);
                List<string> arr;
                if (!groups.TryGetValue(g, out arr)) { arr = new List<string>(); groups[g] = arr; }
                arr.Add(u);
            }
            var tags = new List<string>();
            var tagSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in TagLinkRx.Matches(body))
            {
                var t = System.Net.WebUtility.UrlDecode(m.Groups[1].Value).Trim();
                if (t.Length > 0 && !t.Contains("#") && tagSeen.Add(t)) tags.Add(t);
            }
            return new Dictionary<string, object>
            {
                { "slug", slug }, { "title", title }, { "url", Base + slug },
                { "status", status }, { "era", era }, { "bracket", bracket },
                { "tags", tags }, { "groups", groups },
                { "summary", plain.Length > 1200 ? plain.Substring(0, 1200) + "…" : plain },
                { "links", links }
            };
        }
    }

    internal sealed class SqliteDb : IDisposable
    {
        const string DLL = "winsqlite3.dll";
        const int SQLITE_OK = 0, SQLITE_ROW = 100, SQLITE_DONE = 101;
        const int OPEN_READWRITE = 2, OPEN_CREATE = 4, OPEN_FULLMUTEX = 0x10000;

        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr err);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr sqlite3_errmsg(IntPtr db);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, IntPtr tail);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_bind_text(IntPtr stmt, int idx, byte[] val, int n, IntPtr destructor);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_bind_null(IntPtr stmt, int idx);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_column_bytes(IntPtr stmt, int col);
        [DllImport(DLL, CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_column_count(IntPtr stmt);

        static readonly IntPtr Transient = new IntPtr(-1);

        IntPtr _db;
        readonly object _gate = new object();

        public SqliteDb(string path)
        {
            IntPtr db;
            int rc = sqlite3_open_v2(Nz(path), out db, OPEN_READWRITE | OPEN_CREATE | OPEN_FULLMUTEX, IntPtr.Zero);
            if (rc != SQLITE_OK)
            {
                if (db != IntPtr.Zero) { try { sqlite3_close(db); } catch { } }
                throw new InvalidOperationException("sqlite3_open_v2 rc=" + rc);
            }
            _db = db;
        }

        static byte[] Nz(string s)
        {
            var b = Encoding.UTF8.GetBytes(s ?? "");
            var z = new byte[b.Length + 1];
            Buffer.BlockCopy(b, 0, z, 0, b.Length);
            return z;
        }

        string ErrMsg()
        {
            try { return Marshal.PtrToStringAnsi(sqlite3_errmsg(_db)); } catch { return ""; }
        }

        IntPtr Prepare(string sql)
        {
            IntPtr stmt;
            int rc = sqlite3_prepare_v2(_db, Nz(sql), -1, out stmt, IntPtr.Zero);
            if (rc != SQLITE_OK) throw new InvalidOperationException("sqlite3_prepare_v2 rc=" + rc + " " + ErrMsg());
            return stmt;
        }

        void Bind(IntPtr stmt, string[] args)
        {
            if (args == null) return;
            for (int i = 0; i < args.Length; i++)
            {
                var v = args[i];
                if (v == null) { sqlite3_bind_null(stmt, i + 1); continue; }
                int rc = sqlite3_bind_text(stmt, i + 1, Nz(v), -1, Transient);
                if (rc != SQLITE_OK) throw new InvalidOperationException("sqlite3_bind_text rc=" + rc);
            }
        }

        static string ColText(IntPtr stmt, int col)
        {
            var p = sqlite3_column_text(stmt, col);
            if (p == IntPtr.Zero) return "";
            int n = sqlite3_column_bytes(stmt, col);
            if (n <= 0) return "";
            var buf = new byte[n];
            Marshal.Copy(p, buf, 0, n);
            return Encoding.UTF8.GetString(buf);
        }

        public void Exec(string sql, params string[] args)
        {
            lock (_gate)
            {
                IntPtr stmt = Prepare(sql);
                try
                {
                    Bind(stmt, args);
                    int rc = sqlite3_step(stmt);
                    if (rc != SQLITE_DONE && rc != SQLITE_ROW) throw new InvalidOperationException("sqlite3_step rc=" + rc + " " + ErrMsg());
                }
                finally { sqlite3_finalize(stmt); }
            }
        }

        public List<string[]> Query(string sql, params string[] args)
        {
            lock (_gate)
            {
                var rows = new List<string[]>();
                IntPtr stmt = Prepare(sql);
                try
                {
                    Bind(stmt, args);
                    while (true)
                    {
                        int rc = sqlite3_step(stmt);
                        if (rc == SQLITE_DONE) break;
                        if (rc != SQLITE_ROW) throw new InvalidOperationException("sqlite3_step rc=" + rc + " " + ErrMsg());
                        int n = sqlite3_column_count(stmt);
                        var row = new string[n];
                        for (int i = 0; i < n; i++) row[i] = ColText(stmt, i);
                        rows.Add(row);
                    }
                }
                finally { sqlite3_finalize(stmt); }
                return rows;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_db != IntPtr.Zero)
                {
                    try { sqlite3_close(_db); } catch { }
                    _db = IntPtr.Zero;
                }
            }
        }
    }

    internal sealed class VideoRec
    {
        public string Id = "";
        public string Platform = "";
        public string PlatformVideoId = "";
        public string CanonicalUrl = "";
        public string Title = "";
        public string Description = "";
        public string CreatorName = "";
        public string CreatorId = "";
        public string PublishedAt = "";
        public int DurationSeconds;
        public string Language = "";
        public string Category = "";
        public string OriginalUrl = "";
        public string Tags = "";
        public string FirstSeenAt = "";
        public string LicenseStatus = "Unknown";
        public string ModelVersion = "";
        public string CreatedAt = "";
        public string UpdatedAt = "";
        // 关联信息
        public string Status = "";
        public string LastCheckedAt = "";
        public string LastErrorCode = "";
        public int EvidenceCount;
        public int AssetCount;
        public string ThumbnailUrl = "";
    }

    internal sealed class VideoAvailabilityRec
    {
        public string Id = "";
        public string VideoId = "";
        public string Status = "";
        public string CheckedAt = "";
        public string CheckMethod = "";
        public string Region = "";
        public string EvidenceId = "";
        public string ErrorCode = "";
    }

    // yt-dlp 定位：安装目录旁（捆绑） > SHIDANG_YTDLP 环境变量。找不到返回 null（前端隐藏下载按钮）
    internal static class YtDlp
    {
        public static string Resolve()
        {
            try
            {
                var beside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "yt-dlp.exe");
                if (File.Exists(beside)) return beside;
                var env = Environment.GetEnvironmentVariable("SHIDANG_YTDLP");
                if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
            }
            catch { }
            return null;
        }

        // ffmpeg 定位：安装目录旁 > SHIDANG_FFMPEG。没有则下载无声视频流（证据注释里如实说明）
        public static string ResolveFfmpeg()
        {
            try
            {
                var beside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
                if (File.Exists(beside)) return beside;
                var env = Environment.GetEnvironmentVariable("SHIDANG_FFMPEG");
                if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
            }
            catch { }
            return null;
        }
    }

    internal sealed class VideoEvidenceRec
    {
        public string Id = "";
        public string VideoId = "";
        public string EvidenceType = "";
        public string SourceUrl = "";
        public string SourcePlatform = "";
        public string CapturedAt = "";
        public string ObservedAt = "";
        public string ContentHash = "";
        public string Notes = "";
        public string Reliability = "";
    }

    internal sealed class VideoAssetRec
    {
        public string Id = "";
        public string VideoId = "";
        public string AssetType = "";
        public string FilePath = "";
        public string OriginalUrl = "";
        public string MimeType = "";
        public long FileSize;
        public string SHA256 = "";
        public string SourceType = "";
        public string LicenseInfo = "";
        public string AcquisitionMethod = "";
        public string AcquiredAt = "";
        public string PermissionStatus = "";
    }

    internal sealed class VideoStore
    {
        public readonly bool Ready;
        public readonly string LastError;
        readonly SqliteDb _db;
        readonly object _gate = new object();

        public VideoStore(string dataDir)
        {
            try
            {
                _dataDir = dataDir;
                var dir = Path.Combine(dataDir, "video");
                Directory.CreateDirectory(dir);
                var dbPath = Path.Combine(dir, "shidang.db");
                _db = new SqliteDb(dbPath);
                InitSchema();
                Storage.Migrate(_db, dbPath);
                Ready = true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Ready = false;
                Log.Warn("视频考古库不可用：" + ex.Message);
            }
        }

        static string Now() { return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"); }

        void InitSchema()
        {
            _db.Exec(@"CREATE TABLE IF NOT EXISTS Videos(
                Id TEXT PRIMARY KEY,
                Platform TEXT NOT NULL,
                PlatformVideoId TEXT,
                CanonicalUrl TEXT NOT NULL,
                Title TEXT, Description TEXT, CreatorName TEXT, CreatorId TEXT,
                PublishedAt TEXT, DurationSeconds INTEGER, Language TEXT, Category TEXT,
                CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL)");
            _db.Exec("CREATE UNIQUE INDEX IF NOT EXISTS ix_videos_pid ON Videos(Platform, PlatformVideoId)");
            _db.Exec(@"CREATE TABLE IF NOT EXISTS VideoAvailability(
                Id TEXT PRIMARY KEY, VideoId TEXT NOT NULL, Status TEXT NOT NULL, CheckedAt TEXT NOT NULL,
                CheckMethod TEXT, Region TEXT, EvidenceId TEXT, ErrorCode TEXT)");
            _db.Exec(@"CREATE TABLE IF NOT EXISTS Assets(
                Id TEXT PRIMARY KEY, VideoId TEXT NOT NULL, AssetType TEXT NOT NULL, FilePath TEXT, OriginalUrl TEXT,
                MimeType TEXT, FileSize INTEGER, SHA256 TEXT, SourceType TEXT, LicenseInfo TEXT,
                AcquisitionMethod TEXT, AcquiredAt TEXT, PermissionStatus TEXT)");
            _db.Exec(@"CREATE TABLE IF NOT EXISTS Evidence(
                Id TEXT PRIMARY KEY, VideoId TEXT NOT NULL, EvidenceType TEXT NOT NULL, SourceUrl TEXT,
                SourcePlatform TEXT, CapturedAt TEXT NOT NULL, ObservedAt TEXT, ContentHash TEXT, Notes TEXT, Reliability TEXT)");
        }

        const string VideoColumns = "Id,Platform,PlatformVideoId,CanonicalUrl,Title,Description,CreatorName,CreatorId,PublishedAt,DurationSeconds,Language,Category,OriginalUrl,Tags,FirstSeenAt,LicenseStatus,ModelVersion,CreatedAt,UpdatedAt";

        public VideoRec Load(string id)
        {
            if (!Ready || string.IsNullOrEmpty(id)) return null;
            var rows = _db.Query("SELECT " + VideoColumns + " FROM Videos WHERE Id=?", id);
            if (rows.Count == 0) return null;
            return FromRow(rows[0]);
        }

        VideoRec FromRow(string[] r)
        {
            var v = new VideoRec
            {
                Id = r[0], Platform = r[1], PlatformVideoId = r[2], CanonicalUrl = r[3],
                Title = r[4], Description = r[5], CreatorName = r[6], CreatorId = r[7],
                PublishedAt = r[8], Language = r[10], Category = r[11],
                OriginalUrl = r[12], Tags = r[13], FirstSeenAt = r[14],
                LicenseStatus = string.IsNullOrEmpty(r[15]) ? "Unknown" : r[15],
                ModelVersion = r[16], CreatedAt = r[17], UpdatedAt = r[18]
            };
            int ds;
            if (int.TryParse(r[9], out ds)) v.DurationSeconds = ds;
            // 最新状态
            var st = _db.Query("SELECT Status,CheckedAt,ErrorCode FROM VideoAvailability WHERE VideoId=? ORDER BY CheckedAt DESC, rowid DESC LIMIT 1", v.Id);
            if (st.Count > 0) { v.Status = st[0][0]; v.LastCheckedAt = st[0][1]; v.LastErrorCode = st[0][2]; }
            var ec = _db.Query("SELECT COUNT(*) FROM Evidence WHERE VideoId=?", v.Id);
            if (ec.Count > 0) int.TryParse(ec[0][0], out v.EvidenceCount);
            var ac = _db.Query("SELECT COUNT(*) FROM Assets WHERE VideoId=?", v.Id);
            if (ac.Count > 0) int.TryParse(ac[0][0], out v.AssetCount);
            var th = _db.Query("SELECT OriginalUrl FROM Assets WHERE VideoId=? AND AssetType='Thumbnail' ORDER BY rowid DESC LIMIT 1", v.Id);
            if (th.Count > 0) v.ThumbnailUrl = th[0][0];
            return v;
        }

        public VideoRec FindByPlatform(string platform, string platformVideoId)
        {
            if (!Ready || string.IsNullOrEmpty(platformVideoId)) return null;
            var rows = _db.Query("SELECT Id FROM Videos WHERE Platform=? AND PlatformVideoId=? LIMIT 1", platform ?? "", platformVideoId);
            if (rows.Count == 0) return null;
            return Load(rows[0][0]);
        }

        // 新增或合并已有记录（同平台 + 同平台视频ID 去重）
        public VideoRec Upsert(VideoRec v)
        {
            if (!Ready) return null;
            lock (_gate)
            {
                var now = Now();
                var existing = FindByPlatform(v.Platform, v.PlatformVideoId);
                if (existing != null)
                {
                    if (!string.IsNullOrEmpty(v.Title)) existing.Title = v.Title;
                    if (!string.IsNullOrEmpty(v.Description)) existing.Description = v.Description;
                    if (!string.IsNullOrEmpty(v.CreatorName)) existing.CreatorName = v.CreatorName;
                    if (!string.IsNullOrEmpty(v.CreatorId)) existing.CreatorId = v.CreatorId;
                    if (!string.IsNullOrEmpty(v.PublishedAt)) existing.PublishedAt = v.PublishedAt;
                    if (v.DurationSeconds > 0) existing.DurationSeconds = v.DurationSeconds;
                    if (!string.IsNullOrEmpty(v.CanonicalUrl)) existing.CanonicalUrl = v.CanonicalUrl;
                    if (!string.IsNullOrEmpty(v.Language)) existing.Language = v.Language;
                    if (!string.IsNullOrEmpty(v.Category)) existing.Category = v.Category;
                    if (!string.IsNullOrEmpty(v.OriginalUrl)) existing.OriginalUrl = v.OriginalUrl;
                    if (!string.IsNullOrEmpty(v.Tags)) existing.Tags = v.Tags;
                    if (!string.IsNullOrEmpty(v.FirstSeenAt)) existing.FirstSeenAt = v.FirstSeenAt;
                    if (!string.IsNullOrEmpty(v.LicenseStatus)) existing.LicenseStatus = VideoModel.CanonicalizeLicense(v.LicenseStatus);
                    _db.Exec("UPDATE Videos SET CanonicalUrl=?,Title=?,Description=?,CreatorName=?,CreatorId=?,PublishedAt=?,DurationSeconds=?,Language=?,Category=?,OriginalUrl=?,Tags=?,FirstSeenAt=?,LicenseStatus=?,UpdatedAt=? WHERE Id=?",
                        existing.CanonicalUrl, existing.Title, existing.Description, existing.CreatorName, existing.CreatorId,
                        existing.PublishedAt, existing.DurationSeconds.ToString(CultureInfo.InvariantCulture),
                        existing.Language, existing.Category, existing.OriginalUrl ?? "", existing.Tags ?? "",
                        existing.FirstSeenAt ?? "", existing.LicenseStatus, now, existing.Id);
                    Storage.FtsSync(_db, existing.Id, existing.Title, existing.Description, existing.CreatorName, existing.Tags);
                    return Load(existing.Id);
                }
                if (string.IsNullOrEmpty(v.Id)) v.Id = Guid.NewGuid().ToString("N");
                v.CreatedAt = now; v.UpdatedAt = now;
                if (string.IsNullOrEmpty(v.FirstSeenAt)) v.FirstSeenAt = now;
                v.LicenseStatus = VideoModel.CanonicalizeLicense(v.LicenseStatus);
                v.ModelVersion = VideoModel.ModelVersion;
                _db.Exec("INSERT INTO Videos(Id,Platform,PlatformVideoId,CanonicalUrl,Title,Description,CreatorName,CreatorId,PublishedAt,DurationSeconds,Language,Category,OriginalUrl,Tags,FirstSeenAt,LicenseStatus,ModelVersion,CreatedAt,UpdatedAt) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)",
                    v.Id, v.Platform ?? "", v.PlatformVideoId ?? "", v.CanonicalUrl ?? "", v.Title ?? "", v.Description ?? "",
                    v.CreatorName ?? "", v.CreatorId ?? "", v.PublishedAt ?? "",
                    v.DurationSeconds.ToString(CultureInfo.InvariantCulture), v.Language ?? "", v.Category ?? "",
                    v.OriginalUrl ?? v.CanonicalUrl ?? "", v.Tags ?? "", v.FirstSeenAt, v.LicenseStatus, v.ModelVersion, now, now);
                Storage.FtsSync(_db, v.Id, v.Title, v.Description, v.CreatorName, v.Tags);
                return Load(v.Id);
            }
        }

        public List<VideoRec> List(string q, int page, int pageSize, out int total)
        {
            total = 0;
            if (!Ready) return new List<VideoRec>();
            page = Math.Max(1, page); pageSize = Math.Max(1, Math.Min(100, pageSize));
            var where = "";
            var args = new List<string>();
            if (!string.IsNullOrWhiteSpace(q))
            {
                // 转义 LIKE 通配符：用户输入的 % 与 _ 按字面匹配，不充当通配符
                var like = "%" + q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                where = " WHERE (Title LIKE ? ESCAPE '\\' OR CreatorName LIKE ? ESCAPE '\\' OR Description LIKE ? ESCAPE '\\' OR CanonicalUrl LIKE ? ESCAPE '\\')";
                args.Add(like); args.Add(like); args.Add(like); args.Add(like);
            }
            var c = _db.Query("SELECT COUNT(*) FROM Videos" + where, args.ToArray());
            if (c.Count > 0) int.TryParse(c[0][0], out total);
            var sql = "SELECT Id FROM Videos" + where + " ORDER BY UpdatedAt DESC, rowid DESC LIMIT ? OFFSET ?";
            var a2 = new List<string>(args) { pageSize.ToString(CultureInfo.InvariantCulture), ((page - 1) * pageSize).ToString(CultureInfo.InvariantCulture) };
            var rows = _db.Query(sql, a2.ToArray());
            var list = new List<VideoRec>();
            foreach (var r in rows) { var v = Load(r[0]); if (v != null) list.Add(v); }
            return list;
        }

        public VideoAvailabilityRec AddAvailability(string videoId, string status, string checkMethod, string errorCode, string evidenceId)
        {
            var rec = new VideoAvailabilityRec
            {
                Id = Guid.NewGuid().ToString("N"), VideoId = videoId, Status = status ?? "Unknown",
                CheckedAt = Now(), CheckMethod = checkMethod ?? "", ErrorCode = errorCode ?? "", EvidenceId = evidenceId ?? ""
            };
            if (Ready)
                _db.Exec("INSERT INTO VideoAvailability(Id,VideoId,Status,CheckedAt,CheckMethod,Region,EvidenceId,ErrorCode) VALUES(?,?,?,?,?,?,?,?)",
                    rec.Id, rec.VideoId, rec.Status, rec.CheckedAt, rec.CheckMethod, "", rec.EvidenceId, rec.ErrorCode);
            return rec;
        }

        public List<VideoAvailabilityRec> AvailabilityHistory(string videoId)
        {
            var list = new List<VideoAvailabilityRec>();
            if (!Ready) return list;
            var rows = _db.Query("SELECT Id,VideoId,Status,CheckedAt,CheckMethod,Region,EvidenceId,ErrorCode FROM VideoAvailability WHERE VideoId=? ORDER BY rowid DESC LIMIT 50", videoId);
            foreach (var r in rows)
                list.Add(new VideoAvailabilityRec { Id = r[0], VideoId = r[1], Status = r[2], CheckedAt = r[3], CheckMethod = r[4], Region = r[5], EvidenceId = r[6], ErrorCode = r[7] });
            return list;
        }

        // 证据内容完整性哈希：对证据核心字段做 SHA-256（前 16 字节十六进制），
        // 调用方未显式提供时自动计算——落实"每条证据可追溯到完整性（哈希）"的设计要求
        public static string EvidenceHash(params string[] parts)
        {
            try
            {
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    var raw = Encoding.UTF8.GetBytes(string.Join("\u0001", parts));
                    var h = sha.ComputeHash(raw);
                    var sb = new StringBuilder(32);
                    for (int i = 0; i < 16; i++) sb.Append(h[i].ToString("x2", CultureInfo.InvariantCulture));
                    return sb.ToString();
                }
            }
            catch { return ""; }
        }

        public void AddEvidence(VideoEvidenceRec e)
        {
            if (!Ready) return;
            if (string.IsNullOrEmpty(e.Id)) e.Id = Guid.NewGuid().ToString("N");
            if (string.IsNullOrEmpty(e.CapturedAt)) e.CapturedAt = Now();
            e.VideoId = e.VideoId ?? ""; e.EvidenceType = e.EvidenceType ?? ""; e.SourceUrl = e.SourceUrl ?? "";
            e.SourcePlatform = e.SourcePlatform ?? ""; e.ObservedAt = e.ObservedAt ?? ""; e.ContentHash = e.ContentHash ?? "";
            e.Notes = e.Notes ?? ""; e.Reliability = e.Reliability ?? "";
            if (string.IsNullOrEmpty(e.ContentHash))
                e.ContentHash = EvidenceHash(e.VideoId, e.EvidenceType, e.SourceUrl, e.SourcePlatform, e.CapturedAt, e.Notes, e.Reliability);
            _db.Exec("INSERT INTO Evidence(Id,VideoId,EvidenceType,SourceUrl,SourcePlatform,CapturedAt,ObservedAt,ContentHash,Notes,Reliability) VALUES(?,?,?,?,?,?,?,?,?,?)",
                e.Id, e.VideoId, e.EvidenceType, e.SourceUrl, e.SourcePlatform, e.CapturedAt, e.ObservedAt, e.ContentHash, e.Notes, e.Reliability);
        }

        public List<VideoEvidenceRec> EvidenceList(string videoId)
        {
            var list = new List<VideoEvidenceRec>();
            if (!Ready) return list;
            var rows = _db.Query("SELECT Id,VideoId,EvidenceType,SourceUrl,SourcePlatform,CapturedAt,ObservedAt,ContentHash,Notes,Reliability FROM Evidence WHERE VideoId=? ORDER BY rowid DESC LIMIT 100", videoId);
            foreach (var r in rows)
                list.Add(new VideoEvidenceRec { Id = r[0], VideoId = r[1], EvidenceType = r[2], SourceUrl = r[3], SourcePlatform = r[4], CapturedAt = r[5], ObservedAt = r[6], ContentHash = r[7], Notes = r[8], Reliability = r[9] });
            return list;
        }

        public bool HasEvidence(string videoId, string evidenceType, string sourceUrl)
        {
            if (!Ready) return false;
            var rows = _db.Query("SELECT COUNT(*) FROM Evidence WHERE VideoId=? AND EvidenceType=? AND SourceUrl=?", videoId, evidenceType ?? "", sourceUrl ?? "");
            int n;
            return rows.Count > 0 && int.TryParse(rows[0][0], out n) && n > 0;
        }

        public void AddAsset(VideoAssetRec a)
        {
            if (!Ready) return;
            if (string.IsNullOrEmpty(a.Id)) a.Id = Guid.NewGuid().ToString("N");
            if (string.IsNullOrEmpty(a.AcquiredAt)) a.AcquiredAt = Now();
            a.VideoId = a.VideoId ?? ""; a.AssetType = a.AssetType ?? ""; a.FilePath = a.FilePath ?? ""; a.OriginalUrl = a.OriginalUrl ?? "";
            a.MimeType = a.MimeType ?? ""; a.SHA256 = a.SHA256 ?? ""; a.SourceType = a.SourceType ?? "";
            a.LicenseInfo = a.LicenseInfo ?? ""; a.AcquisitionMethod = a.AcquisitionMethod ?? ""; a.PermissionStatus = a.PermissionStatus ?? "Unknown";
            _db.Exec("INSERT INTO Assets(Id,VideoId,AssetType,FilePath,OriginalUrl,MimeType,FileSize,SHA256,SourceType,LicenseInfo,AcquisitionMethod,AcquiredAt,PermissionStatus) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?)",
                a.Id, a.VideoId, a.AssetType, a.FilePath, a.OriginalUrl, a.MimeType, a.FileSize.ToString(CultureInfo.InvariantCulture),
                a.SHA256, a.SourceType, a.LicenseInfo, a.AcquisitionMethod, a.AcquiredAt, a.PermissionStatus);
        }

        public bool HasAsset(string videoId, string assetType, string originalUrl)
        {
            if (!Ready) return false;
            var rows = _db.Query("SELECT COUNT(*) FROM Assets WHERE VideoId=? AND AssetType=? AND OriginalUrl=?", videoId, assetType ?? "", originalUrl ?? "");
            int n;
            return rows.Count > 0 && int.TryParse(rows[0][0], out n) && n > 0;
        }

        public List<VideoAssetRec> Assets(string videoId)
        {
            var list = new List<VideoAssetRec>();
            if (!Ready) return list;
            var rows = _db.Query("SELECT Id,VideoId,AssetType,FilePath,OriginalUrl,MimeType,FileSize,SHA256,SourceType,LicenseInfo,AcquisitionMethod,AcquiredAt,PermissionStatus FROM Assets WHERE VideoId=? ORDER BY rowid DESC LIMIT 100", videoId);
            foreach (var r in rows)
            {
                long sz; long.TryParse(r[6], out sz);
                list.Add(new VideoAssetRec { Id = r[0], VideoId = r[1], AssetType = r[2], FilePath = r[3], OriginalUrl = r[4], MimeType = r[5], FileSize = sz, SHA256 = r[7], SourceType = r[8], LicenseInfo = r[9], AcquisitionMethod = r[10], AcquiredAt = r[11], PermissionStatus = r[12] });
            }
            return list;
        }

        // Day 3/4: relations, license, config, favorites, integrity and backup APIs
        public VideoRelationRec AddRelation(VideoRelationRec rel)
        {
            if (!Ready || rel == null || string.IsNullOrEmpty(rel.VideoId) || string.IsNullOrEmpty(rel.RelatedVideoId)) return null;
            if (!VideoModel.IsRelation(rel.RelationType) || !VideoModel.IsConfidenceValid(rel.Confidence)) return null;
            lock (_gate)
            {
                var now = Now();
                if (string.IsNullOrEmpty(rel.Id)) rel.Id = Guid.NewGuid().ToString("N");
                if (string.IsNullOrEmpty(rel.CreatedAt)) rel.CreatedAt = now;
                rel.UpdatedAt = now;
                _db.Exec(@"INSERT INTO VideoRelations(Id,VideoId,RelatedVideoId,RelationType,Confidence,Source,ConfirmedByUser,Notes,CreatedAt,UpdatedAt)
                    VALUES(?,?,?,?,?,?,?,?,?,?)", rel.Id, rel.VideoId, rel.RelatedVideoId, rel.RelationType,
                    rel.Confidence.ToString(CultureInfo.InvariantCulture), rel.Source ?? "",
                    rel.ConfirmedByUser ? "1" : "0", rel.Notes ?? "", rel.CreatedAt, rel.UpdatedAt);
                return rel;
            }
        }

        public List<VideoRelationRec> Relations(string videoId)
        {
            var list = new List<VideoRelationRec>();
            if (!Ready) return list;
            var rows = _db.Query("SELECT Id,VideoId,RelatedVideoId,RelationType,Confidence,Source,ConfirmedByUser,Notes,CreatedAt,UpdatedAt FROM VideoRelations WHERE VideoId=? OR RelatedVideoId=? ORDER BY rowid DESC LIMIT 200", videoId, videoId);
            foreach (var r in rows)
            {
                double conf; double.TryParse(r[4], out conf);
                list.Add(new VideoRelationRec
                {
                    Id = r[0], VideoId = r[1], RelatedVideoId = r[2], RelationType = r[3],
                    Confidence = conf, Source = r[5], ConfirmedByUser = r[6] == "1",
                    Notes = r[7], CreatedAt = r[8], UpdatedAt = r[9]
                });
            }
            return list;
        }

        public string SetLicense(string videoId, string rawLicense)
        {
            if (!Ready || string.IsNullOrEmpty(videoId)) return "Unknown";
            var lic = VideoModel.CanonicalizeLicense(rawLicense);
            lock (_gate)
            {
                _db.Exec("UPDATE Videos SET LicenseStatus=?,UpdatedAt=? WHERE Id=?", lic, Now(), videoId);
                _db.Exec("INSERT OR REPLACE INTO UserConfig(Key,Value,UpdatedAt) VALUES(?,?,?)", "license:" + videoId, lic, Now());
            }
            return lic;
        }

        public bool SetFavorite(string videoId, bool on)
        {
            if (!Ready || string.IsNullOrEmpty(videoId)) return false;
            lock (_gate)
            {
                if (on) _db.Exec("INSERT OR IGNORE INTO Favorites(VideoId,CreatedAt) VALUES(?,?)", videoId, Now());
                else _db.Exec("DELETE FROM Favorites WHERE VideoId=?", videoId);
            }
            return true;
        }

        public bool IsFavorite(string videoId)
        {
            if (!Ready || string.IsNullOrEmpty(videoId)) return false;
            var rows = _db.Query("SELECT COUNT(*) FROM Favorites WHERE VideoId=?", videoId);
            int n;
            return rows.Count > 0 && int.TryParse(rows[0][0], out n) && n > 0;
        }

        public void SetConfig(string key, string value)
        {
            if (!Ready || string.IsNullOrEmpty(key)) return;
            lock (_gate) _db.Exec("INSERT OR REPLACE INTO UserConfig(Key,Value,UpdatedAt) VALUES(?,?,?)", key, value ?? "", Now());
        }

        public string GetConfig(string key)
        {
            if (!Ready || string.IsNullOrEmpty(key)) return "";
            var rows = _db.Query("SELECT Value FROM UserConfig WHERE Key=?", key);
            return rows.Count > 0 ? rows[0][0] : "";
        }

        public void FtsSyncRecord(string id, string title, string description, string creator, string tags)
        {
            if (Ready) Storage.FtsSync(_db, id, title, description, creator, tags);
        }
        public List<string> FtsQuery(string q) { return Ready ? Storage.FtsSearch(_db, q) : new List<string>(); }
        public string Integrity() { return Ready ? Storage.IntegrityCheck(_db) : "not_ready"; }
        public int SchemaVersion() { return Ready ? Storage.SchemaUserVersion(_db) : 0; }
        public List<string[]> DuplicateAssets() { return Ready ? Storage.DuplicateAssets(_db) : new List<string[]>(); }
        public string BackupNow(string tag) { return Ready ? Storage.BackupDb(Path.Combine(Path.Combine(_dataDir, "video"), "shidang.db"), tag) : ""; }
        public bool Restore(string backupPath) { return Ready && Storage.RestoreBackup(Path.Combine(Path.Combine(_dataDir, "video"), "shidang.db"), backupPath); }

        readonly string _dataDir;
    }

    // ---------------- 链接解析 + 元数据 / 状态检查 ----------------

    internal static class VideoLinks
    {
        // 分享文本自动提取：App 分享常带前后缀文字（【标题】 https://b23.tv/xx 「评论」），
        // 抽出第一个 http(s) 网址再解析，用户不用手动删除文字
        public static string ExtractUrl(string text)
        {
            var s = (text ?? "").Trim();
            if (s.IndexOf("http", StringComparison.OrdinalIgnoreCase) < 0) return s;
            var m = Regex.Match(s, @"https?://[^\s""'<>（）《》【】「」『』），。；！？、]+", RegexOptions.IgnoreCase);
            return m.Success && m.Value.Length > 11 ? m.Value : s;
        }

        // 常见分享短链域：识别为 web 时先展开重定向再解析（302 目标即正式页）
        static readonly string[] ShortLinkHosts = { "b23.tv", "v.douyin.com", "t.cn", "url.cn", "dwz.cn", "m.tb.cn" };

        public static bool IsShareShortLink(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            var host = (u.Host ?? "").ToLowerInvariant();
            foreach (var h in ShortLinkHosts)
                if (host == h || host.EndsWith("." + h, StringComparison.Ordinal)) return true;
            return false;
        }

        // 返回平台 + 平台视频 ID + 规范 URL；无法识别时 platform="web"
        public static bool TryParse(string input, out string platform, out string platformVideoId, out string canonicalUrl)
        {
            platform = "web"; platformVideoId = ""; canonicalUrl = "";
            var orig = ExtractUrl((input ?? "").Trim());
            if (orig.Length == 0) return false;

            // 优酷裸 ID（先于 URL 前缀补全，避免 "https://" 破坏锚定）：粘贴 "id_XMjQ4Mzc2NDI4" /
            // "XMjQ4Mzc2NDI4" / "id_62094107"。实测规则（2027-01）：id_ 串是数字 ID 的伪装形式，
            // Base64 解码值 ÷4 得本体（非 4 倍数样本存在取整差异），故只做解码验证不反推，原始串保真落库
            var mb = Regex.Match(orig, @"^(?:id_)?(X[0-9A-Za-z]{10,34}=*)$", RegexOptions.IgnoreCase);
            if (mb.Success && YoukuIdLooksValid(mb.Groups[1].Value))
            {
                platform = "youku"; platformVideoId = mb.Groups[1].Value;
                canonicalUrl = "https://v.youku.com/v_show/id_" + platformVideoId + ".html";
                return true;
            }
            mb = Regex.Match(orig, @"^id_(\d{5,15})$", RegexOptions.IgnoreCase);
            if (mb.Success)
            {
                platform = "youku"; platformVideoId = mb.Groups[1].Value;
                canonicalUrl = "https://v.youku.com/v_show/id_" + platformVideoId + ".html";
                return true;
            }

            var raw = orig;
            if (raw.IndexOf("://", StringComparison.Ordinal) < 0) raw = "https://" + raw;

            // YouTube
            var m = Regex.Match(raw, @"(?:youtube\.com/(?:watch\?(?:[^#]*&)?v=|shorts/|embed/|live/|v/)|youtu\.be/)([A-Za-z0-9_-]{11})", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                platform = "youtube"; platformVideoId = m.Groups[1].Value;
                canonicalUrl = "https://www.youtube.com/watch?v=" + platformVideoId;
                return true;
            }
            // Vimeo
            m = Regex.Match(raw, @"vimeo\.com/(?:video/)?(\d+)", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                platform = "vimeo"; platformVideoId = m.Groups[1].Value;
                canonicalUrl = "https://vimeo.com/" + platformVideoId;
                return true;
            }
            // Bilibili
            m = Regex.Match(raw, @"bilibili\.com/video/(BV[0-9A-Za-z]{10}|av\d+)", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                platform = "bilibili"; platformVideoId = m.Groups[1].Value;
                canonicalUrl = "https://www.bilibili.com/video/" + platformVideoId;
                return true;
            }
            // 抖音
            m = Regex.Match(raw, @"douyin\.com/video/(\d+)");
            if (m.Success) { platform = "douyin"; platformVideoId = m.Groups[1].Value; canonicalUrl = "https://www.douyin.com/video/" + platformVideoId; return true; }
            // 快手
            m = Regex.Match(raw, @"kuaishou\.com/short-video/([0-9A-Za-z_-]+)");
            if (m.Success) { platform = "kuaishou"; platformVideoId = m.Groups[1].Value; canonicalUrl = "https://www.kuaishou.com/short-video/" + platformVideoId; return true; }
            // 西瓜
            m = Regex.Match(raw, @"ixigua\.com/(\d{6,})");
            if (m.Success) { platform = "ixigua"; platformVideoId = m.Groups[1].Value; canonicalUrl = "https://www.ixigua.com/" + platformVideoId; return true; }
            // 腾讯视频
            m = Regex.Match(raw, @"v\.qq\.com/x/(?:page|cover)/([0-9A-Za-z]+)\.html", RegexOptions.IgnoreCase);
            if (m.Success) { platform = "tencentvideo"; platformVideoId = m.Groups[1].Value; canonicalUrl = "https://v.qq.com/x/page/" + platformVideoId + ".html"; return true; }
            // 优酷（完整 URL）
            m = Regex.Match(raw, @"youku\.com/v_show/id_([0-9A-Za-z=]+)\.html", RegexOptions.IgnoreCase);
            if (m.Success) { platform = "youku"; platformVideoId = m.Groups[1].Value; canonicalUrl = "https://v.youku.com/v_show/id_" + platformVideoId + ".html"; return true; }
            // 爱奇艺
            m = Regex.Match(raw, @"iqiyi\.com/v_([0-9a-z]+)\.html", RegexOptions.IgnoreCase);
            if (m.Success) { platform = "iqiyi"; platformVideoId = m.Groups[1].Value; canonicalUrl = "https://www.iqiyi.com/v_" + platformVideoId + ".html"; return true; }
            // 央视网节目库（tv/v 子域的 VIDE 详情页；栏目页等无 VIDE 号的走 web 兜底）
            m = Regex.Match(raw, @"(?:tv|v)\.cctv\.com/(?:\d{4}/\d{2}/\d{2}/)?(VIDE[A-Za-z0-9]+)\.shtml", RegexOptions.IgnoreCase);
            if (m.Success) { platform = "cctv"; platformVideoId = m.Groups[1].Value; canonicalUrl = raw; return true; }

            // Internet Archive 馆藏视频
            m = Regex.Match(raw, @"archive\.org/details/([^/?#\s]+)", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                platform = "internetarchive"; platformVideoId = m.Groups[1].Value;
                canonicalUrl = "https://archive.org/details/" + platformVideoId;
                return true;
            }

            // 其他：仅记录 URL（要求确实像域名，否则判为无法解析）
            Uri uu;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out uu) || uu.Host.IndexOf('.') < 0)
            {
                platform = "web"; platformVideoId = ""; canonicalUrl = "";
                return false;
            }
            canonicalUrl = uu.ToString();
            platform = "web";
            platformVideoId = ShortHash(canonicalUrl);
            return true;
        }

        // 优酷伪装 ID 软验证：首字符 X 是伪装标记，Base64 载荷从第 2 字符开始
        // （XMjQ4Mzc2NDI4 -> 解码 MjQ4Mzc2NDI4 -> 248376428）。仅用于判定归属，解码值不落库
        // （解码值÷4 才是数字 ID，非 4 倍数样本存在取整差异，不在此反推）
        static bool YoukuIdLooksValid(string s)
        {
            try
            {
                if (s.Length < 2) return false;
                if (s[0] != 'X' && s[0] != 'x') return false;
                var b64 = s.Substring(1);
                var pad = (4 - b64.Length % 4) % 4;
                if (pad == 3) return false;             // Base64 长度模 4 余 3 非法
                if (pad > 0 && b64.IndexOf('=') < 0) b64 = b64.PadRight(b64.Length + pad, '=');
                var bytes = Convert.FromBase64String(b64);
                if (bytes.Length == 0) return false;
                foreach (var b in bytes)
                    if (b < 48 || b > 57) return false; // 载荷应为纯数字串
                return true;
            }
            catch { return false; }
        }

        public static string ShortHash(string s)
        {
            using (var sha = System.Security.Cryptography.SHA1.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes(s ?? ""));
                var sb = new StringBuilder();
                for (int i = 0; i < 8; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }

        // 交给外部进程（yt-dlp）的媒体地址净化（AUD-001）：
        // 只接受 http/https，拒绝带 userinfo 的地址，并统一取 Uri.AbsoluteUri（百分号编码后的绝对形式）；
        // 结果必须全部是可打印 ASCII 且不含双引号/反斜杠。这样 URL 只能作为一个完整参数传入，
        // 无法借空白、引号或换行切割/伪造额外选项（如 --exec）。
        public static bool TrySanitizeMediaUrl(string url, out string safe)
        {
            safe = "";
            if (string.IsNullOrEmpty(url)) return false;
            var s = url.Trim();
            if (s.Length == 0) return false;
            Uri u;
            if (!Uri.TryCreate(s, UriKind.Absolute, out u)) return false;
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
            if (!string.IsNullOrEmpty(u.UserInfo)) return false;
            if (string.IsNullOrEmpty(u.Host) || u.Host.IndexOf('.') < 0) return false;
            string abs;
            try { abs = u.AbsoluteUri; } catch { return false; }
            if (abs.Length > 2048) return false;
            foreach (var ch in abs)
                if (ch < 0x21 || ch > 0x7e || ch == '"' || ch == '\\') return false;
            safe = abs;
            return true;
        }
    }

    internal sealed class VideoMetaResult
    {
        public string Title = "";
        public string Description = "";
        public string CreatorName = "";
        public string CreatorId = "";
        public string PublishedAt = "";
        public int DurationSeconds;
        public string ThumbnailUrl = "";
        public string Status = "Unknown";     // 可用性判定
        public string ErrorCode = "";
        public string Method = "";
        public bool Ok;
        public string Message = "";
        // BiliPlus 缓存探测结果（第三方恢复源）：说明文本 + 接口地址，供调用方登记证据；空=未探测
        public string BiliPlusNote = "";
        public string BiliPlusUrl = "";
    }

    internal static class VideoMeta
    {
        static string Iso(long unix)
        {
            try { return DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"); }
            catch { return ""; }
        }

        // BV → av：公开算法（Base58 + XOR，bilibili-API-collect 文档）。BV1xx411c7m9 → 7 已实测验证
        public static long Bv2Av(string bvid)
        {
            const long Xor = 23442827791579L, Mask = 2251799813685247L;
            const string Alphabet = "FcwAPNKTMug3GV5Lj7EJnHpWsx4tb8haYeviqBz6rkCy12mUSDQX9RdoZf";
            if (string.IsNullOrEmpty(bvid) || bvid.Length != 12 || !bvid.StartsWith("BV", StringComparison.Ordinal)) return -1;
            var a = bvid.ToCharArray();
            var t3 = a[3]; a[3] = a[9]; a[9] = t3;
            var t4 = a[4]; a[4] = a[7]; a[7] = t4;
            long tmp = 0;
            for (int i = 3; i < 12; i++)
            {
                var idx = Alphabet.IndexOf(a[i]);
                if (idx < 0) return -1;
                tmp = tmp * 58 + idx;
            }
            return (tmp & Mask) ^ Xor;
        }

        // BiliPlus（www.biliplus.com，第三方站）缓存探测：B 站官方 API 判失效后，从它的缓存恢复
        // 标题/简介/作者/发布时间/封面/消失前统计。只回填元数据，绝不改可用性判定（判定只信官方 API）。
        // 探测说明写入 res.BiliPlusNote（含"查过无缓存"的情况），由调用方登记证据
        public static void ProbeBiliPlus(VideoMetaResult res, string vid)
        {
            string aid;
            if (vid.StartsWith("av", StringComparison.OrdinalIgnoreCase)) aid = vid.Substring(2);
            else
            {
                var n = Bv2Av(vid);
                if (n < 0) { res.BiliPlusNote = "BiliPlus 未探测：BV 号转换失败"; return; }
                aid = n.ToString(CultureInfo.InvariantCulture);
            }
            res.BiliPlusUrl = "https://www.biliplus.com/api/view?id=" + aid;
            var r = GetUrl(res.BiliPlusUrl, 12000);
            if (r.StartsWith("ERR|")) { res.BiliPlusNote = "BiliPlus 查询失败（网络）：" + r.Substring(4); return; }
            var sep = r.IndexOf('|');
            if (sep <= 0 || r.Substring(0, sep) != "200") { res.BiliPlusNote = "BiliPlus 查询失败：HTTP " + r.Substring(0, sep); return; }
            var root = Json.Obj(r.Substring(sep + 1));
            if (root == null) { res.BiliPlusNote = "BiliPlus 返回无法解析"; return; }
            var bc = Json.I(root, "code");
            if (bc != 0 || string.IsNullOrEmpty(Json.S(root, "title")))
            {
                // -404 "啥都木有" = 它的缓存也没收录这条（不代表没考古价值，代表没抓到过）
                res.BiliPlusNote = "BiliPlus 无缓存记录（aid=" + aid + (bc != 0 ? "，code=" + bc : "") + "）";
                return;
            }
            if (res.Title.Length == 0) res.Title = Json.S(root, "title");
            if (res.Description.Length == 0) res.Description = Json.S(root, "description");
            if (res.CreatorName.Length == 0) res.CreatorName = Json.S(root, "author");
            if (res.CreatorId.Length == 0) { var mid = Json.L(root, "mid"); if (mid > 0) res.CreatorId = mid.ToString(CultureInfo.InvariantCulture); }
            if (res.PublishedAt.Length == 0) res.PublishedAt = Iso(Json.L(root, "created"));
            if (res.ThumbnailUrl.Length == 0) res.ThumbnailUrl = Json.S(root, "pic");
            var lu = Json.S(root, "lastupdate");
            var stat = "消失前统计：播放 " + Json.L(root, "play") + " · 投币 " + Json.L(root, "coins")
                     + " · 收藏 " + Json.L(root, "favorites") + " · 评论 " + Json.L(root, "review");
            res.Method = "bilibili_api+biliplus";
            res.BiliPlusNote = "BiliPlus 缓存恢复元数据（aid=" + aid
                + (lu.Length > 0 ? "，BiliPlus 最后抓取 " + lu : "") + "，" + stat + "）";
        }

        static readonly object HttpGate = new object();
        static System.Net.Http.HttpClient _sharedHttp;

        // 长驻单例：批量导入 50 条不再每次新建 HttpClient（避免连接/TIME_WAIT 堆积）；
        // 单次请求超时用 CancellationTokenSource 控制（最大 15s < HttpClient 全局 30s）
        static System.Net.Http.HttpClient SharedHttp()
        {
            if (_sharedHttp != null) return _sharedHttp;
            lock (HttpGate)
            {
                if (_sharedHttp == null)
                    _sharedHttp = HttpFactory.Create(TimeSpan.FromSeconds(30), "ShiDang/1.0 (Windows; video arch)");
                return _sharedHttp;
            }
        }

        static string GetUrl(string url, int timeoutMs) => HttpGet(url, timeoutMs);

        // 状态探测专用：不跟随重定向的 HttpClient（AUD-002）。
        // 用途：默认分支 / CCTV 分支需要如实看到 301/302/303/307 本身，才能按「跳转目标不能当作
        // 删除/受限的可靠信号」把 3xx 一律记 Unknown。跟随重定向会拿到终点状态码（如 y404 的 404），
        // 把正常视频误判 Deleted 并污染证据链。JSON API / oEmbed / 短链展开仍用跟随重定向的 SharedHttp。
        static System.Net.Http.HttpClient _probeHttp;
        static System.Net.Http.HttpClient SharedProbeHttp()
        {
            if (_probeHttp != null) return _probeHttp;
            lock (HttpGate)
            {
                if (_probeHttp == null)
                    _probeHttp = HttpFactory.Create(TimeSpan.FromSeconds(30), "ShiDang/1.0 (Windows; video arch)", false);
                return _probeHttp;
            }
        }

        static string GetUrlNoRedirect(string url, int timeoutMs) => HttpGetCore(SharedProbeHttp(), url, timeoutMs);

        // 供模块外（如 CCTV 检索）使用的统一 HTTP GET（"code|body"）
        public static string HttpGet(string url, int timeoutMs) => HttpGetCore(SharedHttp(), url, timeoutMs);

        static string HttpGetCore(System.Net.Http.HttpClient c, string url, int timeoutMs)
        {
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        var resp = c.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).GetAwaiter().GetResult();
                        // 按字节读 + UTF-8 手动解码：ReadAsStringAsync 会校验响应头 charset，
                        // 遇到非法/缺失 charset 的站点（实测 BiliPlus）直接抛异常；字节流不受影响
                        var bytes = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                        var body = Encoding.UTF8.GetString(bytes);
                        return ((int)resp.StatusCode).ToString(CultureInfo.InvariantCulture) + "|" + body;
                    }
                }
                catch (Exception ex)
                {
                    return "ERR|" + ex.Message;
                }
            }
        }

        // 条件 GET：带 If-Modified-Since / If-None-Match，站点未变更时只回 304（零正文传输）
        public static string HttpGetConditional(string url, int timeoutMs, string ifModifiedSince, string ifNoneMatch,
            out string lastModified, out string etag)
        {
            lastModified = ""; etag = "";
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        if (!string.IsNullOrEmpty(ifModifiedSince)) req.Headers.TryAddWithoutValidation("If-Modified-Since", ifModifiedSince);
                        if (!string.IsNullOrEmpty(ifNoneMatch)) req.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
                        var resp = SharedHttp().SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).GetAwaiter().GetResult();
                        IEnumerable<string> vals;
                        if (resp.Content.Headers.TryGetValues("Last-Modified", out vals)) lastModified = vals.FirstOrDefault() ?? "";
                        if (resp.Headers.TryGetValues("ETag", out vals)) etag = vals.FirstOrDefault() ?? "";
                        if ((int)resp.StatusCode == 304) return "304|";
                        var bytes = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                        return ((int)resp.StatusCode).ToString(CultureInfo.InvariantCulture) + "|" + Encoding.UTF8.GetString(bytes);
                    }
                }
                catch (Exception ex) { return "ERR|" + ex.Message; }
            }
        }

        // 跟随重定向拿最终 URL（分享短链 b23.tv / v.douyin.com 等的正式页）；失败返回 ""
        public static string ResolveRedirect(string url, int timeoutMs)
        {
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        var resp = SharedHttp().SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult();
                        return resp.RequestMessage != null && resp.RequestMessage.RequestUri != null
                            ? resp.RequestMessage.RequestUri.ToString() : "";
                    }
                }
                catch (Exception ex) { Log.Warn("短链展开失败：" + ex.Message); return ""; }
            }
        }

        // 抓页面 HTML（2xx 返回 body，否则 null）——供"存档页面"下载流使用
        public static string FetchPage(string url, int timeoutMs)
        {
            var r = GetUrl(url, timeoutMs);
            if (r.StartsWith("ERR|")) { Log.Warn("页面抓取失败：" + r.Substring(4)); return null; }
            var sep = r.IndexOf('|');
            if (sep <= 0 || r.Substring(0, sep).StartsWith("2") == false) return null;
            return r.Substring(sep + 1);
        }

        // 查 Wayback 是否有该页面快照。返回快照 URL（无则空）；查询失败时 error 非空——
        // "查询失败"与"确实没有快照"必须区分（上游实测会返回 200 + error: upstream_error/timeout）
        public static string WaybackSnapshotEx(string url, out string error)
        {
            error = "";
            if (string.IsNullOrEmpty(url)) return "";
            var r = GetUrl("https://archive.org/wayback/available?url=" + Uri.EscapeDataString(url), 12000);
            if (r.StartsWith("ERR|")) { error = "network: " + r.Substring(4); Log.Warn("Wayback 可用性查询失败：" + r.Substring(4)); return ""; }
            var sep = r.IndexOf('|');
            if (sep <= 0) { error = "bad_response"; return ""; }
            var code = r.Substring(0, sep);
            if (code != "200") { error = "http " + code; return ""; }
            var root = Json.Obj(r.Substring(sep + 1));
            if (root == null) { error = "parse"; return ""; }
            var err = Json.D(root, "error");
            if (err != null)
            {
                error = "api: " + Json.S(err, "code") + " " + Json.S(err, "message");
                Log.Warn("Wayback 可用性接口报错：" + error);
                return "";
            }
            var snaps = Json.D(root, "archived_snapshots");
            var closest = Json.D(snaps, "closest");
            if (closest == null) return "";
            if (Json.S(closest, "available").ToLowerInvariant() != "true") return "";
            return Json.S(closest, "url");
        }

        public static string WaybackSnapshot(string url)
        {
            string ignored;
            return WaybackSnapshotEx(url, out ignored);
        }

        // 同步版（供 Handler 直接调用，稳定可控）
        public static VideoMetaResult Fetch(string platform, string vid, string canonicalUrl)
        {
            var res = new VideoMetaResult();
            switch (platform)
            {
                case "youtube":
                    {
                        var url = "https://www.youtube.com/oembed?url=" + Uri.EscapeDataString(canonicalUrl) + "&format=json";
                        var r = GetUrl(url, 12000);
                        if (r.StartsWith("ERR|")) { res.Status = "Unknown"; res.ErrorCode = "network"; res.Method = "oembed"; res.Message = r; return res; }
                        var sep = r.IndexOf('|');
                        var code = r.Substring(0, sep);
                        var body = r.Substring(sep + 1);
                        res.Method = "oembed";
                        if (code == "200")
                        {
                            res.Status = "Available"; res.Ok = true;
                            var d = Json.Obj(body);
                            res.Title = Json.S(d, "title");
                            res.CreatorName = Json.S(d, "author_name");
                            res.ThumbnailUrl = Json.S(d, "thumbnail_url");
                        }
                        // YouTube oEmbed 对"私密/已删除/嵌入禁用"都可能返回 401，无法区分，保守记 Unknown（不猜状态）
                        else if (code == "401") { res.Status = "Unknown"; res.ErrorCode = "401"; }
                        else if (code == "404") { res.Status = "Deleted"; res.ErrorCode = "404"; }
                        else { res.Status = "Unknown"; res.ErrorCode = code; }
                        return res;
                    }
                case "vimeo":
                    {
                        var url = "https://vimeo.com/api/oembed.json?url=" + Uri.EscapeDataString(canonicalUrl);
                        var r = GetUrl(url, 12000);
                        if (r.StartsWith("ERR|")) { res.Status = "Unknown"; res.ErrorCode = "network"; res.Method = "oembed"; res.Message = r; return res; }
                        var sep = r.IndexOf('|');
                        var code = r.Substring(0, sep);
                        var body = r.Substring(sep + 1);
                        res.Method = "oembed";
                        if (code == "200")
                        {
                            res.Status = "Available"; res.Ok = true;
                            var d = Json.Obj(body);
                            res.Title = Json.S(d, "title");
                            res.CreatorName = Json.S(d, "author_name");
                            res.ThumbnailUrl = Json.S(d, "thumbnail_url");
                            res.DurationSeconds = Json.I(d, "duration");
                        }
                        else if (code == "404") { res.Status = "Deleted"; res.ErrorCode = "404"; }
                        else if (code == "403") { res.Status = "Private"; res.ErrorCode = "403"; }
                        else if (code == "401") { res.Status = "LoginRequired"; res.ErrorCode = "401"; }
                        else { res.Status = "Unknown"; res.ErrorCode = code; }
                        return res;
                    }
                case "bilibili":
                    {
                        string qs;
                        if (vid.StartsWith("av", StringComparison.OrdinalIgnoreCase)) qs = "aid=" + Uri.EscapeDataString(vid.Substring(2));
                        else qs = "bvid=" + Uri.EscapeDataString(vid);
                        var url = "https://api.bilibili.com/x/web-interface/view?" + qs;
                        var r = GetUrl(url, 12000);
                        if (r.StartsWith("ERR|")) { res.Status = "Unknown"; res.ErrorCode = "network"; res.Method = "bilibili_api"; res.Message = r; return res; }
                        var sep = r.IndexOf('|');
                        var code = r.Substring(0, sep);
                        var body = r.Substring(sep + 1);
                        res.Method = "bilibili_api";
                        if (code != "200") { res.Status = "Unknown"; res.ErrorCode = code; return res; }
                        var root = Json.Obj(body);
                        if (root == null) { res.Status = "Unknown"; res.ErrorCode = "parse"; return res; }
                        var bc = Json.I(root, "code");
                        if (bc == 0)
                        {
                            res.Status = "Available"; res.Ok = true;
                            var data = Json.D(root, "data");
                            if (data != null)
                            {
                                res.Title = Json.S(data, "title");
                                res.Description = Json.S(data, "desc");
                                res.DurationSeconds = Json.I(data, "duration");
                                var owner = Json.D(data, "owner");
                                if (owner != null) { res.CreatorName = Json.S(owner, "name"); res.CreatorId = Json.S(owner, "mid"); }
                                res.PublishedAt = Iso(Json.L(data, "pubdate"));
                                res.ThumbnailUrl = Json.S(data, "pic");
                            }
                            return res;
                        }
                        res.ErrorCode = bc.ToString(CultureInfo.InvariantCulture);
                        if (bc == -404) res.Status = "Deleted";
                        else if (bc == 62002) res.Status = "Private";
                        else res.Status = "Unknown";
                        // 官方判失效/受限/异常时，查 BiliPlus 缓存做元数据恢复（不改状态判定）；
                        // 探测说明（含"查过无缓存"）由调用方登记为证据
                        try { ProbeBiliPlus(res, vid); }
                        catch (Exception bpx) { res.BiliPlusNote = "BiliPlus 探测异常：" + bpx.Message; }
                        return res;
                    }
                case "internetarchive":
                    {
                        var url = "https://archive.org/metadata/" + Uri.EscapeDataString(vid);
                        var r = GetUrl(url, 15000);
                        res.Method = "archive_metadata";
                        if (r.StartsWith("ERR|")) { res.Status = "Unknown"; res.ErrorCode = "network"; res.Message = r; return res; }
                        var sep = r.IndexOf('|');
                        var code = r.Substring(0, sep);
                        var body = r.Substring(sep + 1);
                        if (code != "200") { res.Status = "Unknown"; res.ErrorCode = code; return res; }
                        var root = Json.Obj(body);
                        if (root == null) { res.Status = "Unknown"; res.ErrorCode = "parse"; return res; }
                        var md = Json.D(root, "metadata");
                        if (md == null)
                        {
                            // HTTP 200 + 无 metadata 字段：IA 对不存在/已移除条目返回空对象，是明确的接口信号；
                            // 解析失败与非 200 已在上面走 Unknown，不会把网络问题误判为删除
                            res.Status = "Deleted"; res.ErrorCode = "no_metadata";
                            return res;
                        }
                        res.Ok = true;
                        res.Title = Json.S(md, "title");
                        res.CreatorName = Json.S(md, "creator");
                        res.Description = Json.S(md, "description");
                        res.PublishedAt = Json.S(md, "date");
                        if (res.PublishedAt.Length == 0) res.PublishedAt = Json.S(md, "year");
                        res.CreatorId = Json.S(md, "identifier");
                        res.ThumbnailUrl = "https://archive.org/services/img/" + Uri.EscapeDataString(vid);
                        // is_dark = true 表示条目已被取下
                        if (Json.S(root, "is_dark").ToLowerInvariant() == "true") res.Status = "Deleted";
                        else res.Status = "Available";
                        return res;
                    }
                case "cctv":
                    {
                        // 央视网详情页状态即可靠信号：实测正常 VIDE 页 200、伪造号 404，区分清晰；
                        // 页面删除 = 官方下架，判 Deleted 有据（302/403 等仍保守记 Unknown）
                        var r = GetUrlNoRedirect(canonicalUrl, 12000);
                        res.Method = "cctv_page";
                        if (r.StartsWith("ERR|")) { res.Status = "Unknown"; res.ErrorCode = "network"; res.Message = r; return res; }
                        var sep = r.IndexOf('|');
                        var code = r.Substring(0, sep);
                        var body = r.Substring(sep + 1);
                        res.ErrorCode = code;
                        if (code == "200")
                        {
                            res.Status = "Available"; res.Ok = true;
                            var mt = Regex.Match(body, @"property=""og:title"" content=""([^""]+)""");
                            if (!mt.Success) mt = Regex.Match(body, @"<title>([^<]+)</title>", RegexOptions.IgnoreCase);
                            if (mt.Success)
                                res.Title = mt.Groups[1].Value.Replace("_央视网", "").Replace("-央视网", "").Replace("_CCTV", "").Trim();
                            var mi = Regex.Match(body, @"property=""og:image"" content=""([^""]+)""");
                            if (mi.Success)
                            {
                                var img = mi.Groups[1].Value;
                                // 央视 og:image 常为协议相对（//p4.img.cctvpic.com/…），规范成绝对地址便于导出分享
                                if (img.StartsWith("//")) img = "https:" + img;
                                res.ThumbnailUrl = img;
                            }
                            return res;
                        }
                        if (code == "404" || code == "410") { res.Status = "Deleted"; return res; }
                        res.Status = "Unknown";
                        return res;
                    }
                default:
                    {
                        // 通用：抓一次页面看 HTTP 状态。
                        // 302 一律记 Unknown：实测优酷/土豆的 h5 播放器对"正常 vid"也会 302 到 y404（videoLimited）错误页，
                        // 跳转目标不能当作删除/受限的可靠信号
                        // 不跟随重定向（GetUrlNoRedirect）：只有看到 3xx 本身才能一律记 Unknown；
                        // 跟随到终点（如优酷 302 → y404）会把正常视频误判 Deleted
                        var r = GetUrlNoRedirect(canonicalUrl, 10000);
                        res.Method = "page_http";
                        if (r.StartsWith("ERR|")) { res.Status = "Unknown"; res.ErrorCode = "network"; res.Message = r; return res; }
                        var sep = r.IndexOf('|');
                        var code = r.Substring(0, sep);
                        var c = 0; int.TryParse(code, out c);
                        if (c >= 200 && c < 300) res.Status = "Available";
                        else if (c == 404 || c == 410) res.Status = "Deleted";
                        else if (c == 401) res.Status = "LoginRequired";
                        else if (c == 403) res.Status = "Unknown";
                        else res.Status = "Unknown";
                        res.ErrorCode = code;
                        return res;
                    }
            }
        }
    }

    // ---------------- Server 部分：/api/video/* ----------------

    internal partial class Server
    {
        readonly object _videoGate = new object();
        VideoStore _video;

        VideoStore VideoDb()
        {
            lock (_videoGate)
            {
                if (_video == null) _video = new VideoStore(_dataDir);
                return _video;
            }
        }

        static object VideoJson(VideoRec v)
        {
            return new
            {
                id = v.Id, platform = v.Platform, platformVideoId = v.PlatformVideoId,
                canonicalUrl = v.CanonicalUrl, title = v.Title, description = v.Description,
                creatorName = v.CreatorName, creatorId = v.CreatorId, publishedAt = v.PublishedAt,
                durationSeconds = v.DurationSeconds, language = v.Language, category = v.Category,
                originalUrl = v.OriginalUrl, tags = v.Tags, firstSeenAt = v.FirstSeenAt,
                licenseStatus = v.LicenseStatus, modelVersion = v.ModelVersion,
                createdAt = v.CreatedAt, updatedAt = v.UpdatedAt,
                status = v.Status, lastCheckedAt = v.LastCheckedAt, lastErrorCode = v.LastErrorCode,
                evidenceCount = v.EvidenceCount, assetCount = v.AssetCount, thumbnailUrl = v.ThumbnailUrl
            };
        }

        void HandleVideoProviders(HttpListenerContext ctx)
        {
            // Day2: 唯一事实来源为 ProviderRegistry；默认 JSON 形状不变（id / name / capabilities×8）
            // Day5: ?detail=1 追加能力声明（授权方式 / 配额 / 限制 / 运行状态），向后兼容
            var detail = QS(ctx, "detail").Equals("1", StringComparison.Ordinal);
            if (detail)
            {
                SendJson(ctx, new
                {
                    ok = true,
                    providers = ProviderRegistry.ToDetailJsonList().ToArray(),
                    authModes = ProviderRegistry.AuthModes
                });
                return;
            }
            SendJson(ctx, new
            {
                ok = true,
                providers = ProviderRegistry.ToJsonList().ToArray()
            });
        }

        // 把 Wayback 快照登记为历史证据；查询失败也记一条轻量证据，
        // 避免"没查成"与"确实没有快照"在证据链里混同（同类型同来源去重，成功后仍会补记快照证据）
        void AddWaybackEvidence(VideoStore store, string videoId, string canonicalUrl, string platform)
        {
            try
            {
                var probe = "https://archive.org/wayback/available?url=" + Uri.EscapeDataString(canonicalUrl);
                string qerr;
                var snap = VideoMeta.WaybackSnapshotEx(canonicalUrl, out qerr);
                if (!string.IsNullOrEmpty(qerr))
                {
                    if (!store.HasEvidence(videoId, "wayback_query_failed", probe))
                        store.AddEvidence(new VideoEvidenceRec
                        {
                            VideoId = videoId, EvidenceType = "wayback_query_failed", SourceUrl = probe, SourcePlatform = "wayback",
                            CapturedAt = "", Notes = "可用性查询失败（不代表没有快照）：" + qerr, Reliability = "public_archive"
                        });
                    return;
                }
                if (string.IsNullOrEmpty(snap)) return;
                if (store.HasEvidence(videoId, "web_snapshot", snap)) return;
                store.AddEvidence(new VideoEvidenceRec
                {
                    VideoId = videoId, EvidenceType = "web_snapshot", SourceUrl = snap, SourcePlatform = "wayback",
                    CapturedAt = "", Notes = "Wayback 存有该视频页面快照（来源平台 " + (platform ?? "") + "）",
                    Reliability = "public_archive"
                });
            }
            catch (Exception ex) { Log.Warn("Wayback 证据登记失败：" + ex.Message); }
        }

        // 浏览器直接存档视频页面：GET /api/video/archive?id=<videoId>——同网页回溯的"存HTML"，
        // 页面 HTML 以下载流交给浏览器保存；同 URL 去重登记为 page_archive 资产（证据，非媒体下载）
        void HandleVideoArchive(HttpListenerContext ctx)
        {
            var store = VideoDb();
            if (!store.Ready) { SendJson(ctx, new { ok = false, message = "视频库不可用：" + (store.LastError ?? "") }, 500); return; }
            var id = QS(ctx, "id").Trim();
            var v = store.Load(id);
            if (v == null) { SendJson(ctx, new { ok = false, message = "未找到该视频" }, 404); return; }
            Uri uu;
            if (!Uri.TryCreate(v.CanonicalUrl, UriKind.Absolute, out uu) || (uu.Scheme != "http" && uu.Scheme != "https"))
            { SendJson(ctx, new { ok = false, message = "链接无效：" + v.CanonicalUrl }, 400); return; }
            var html = VideoMeta.FetchPage(v.CanonicalUrl, 20000);
            if (html == null) { SendJson(ctx, new { ok = false, message = "页面抓取失败（网络或非 2xx）" }, 502); return; }
            var name = ((uu.Host ?? "page") + uu.AbsolutePath).Trim('/');
            if (name.Length == 0 || name.IndexOf('.') < 0) name += ".html";
            else if (!name.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) name = name.Replace('/', '_') + ".html";
            if (name.Length > 90) name = name.Substring(name.Length - 90);
            foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers["Content-Disposition"] = "attachment; filename=\"" + name + "\"";
            var bytes = Encoding.UTF8.GetBytes(html);
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.OutputStream.Close();
            try
            {
                if (!store.HasAsset(v.Id, "page_archive", v.CanonicalUrl))
                    store.AddAsset(new VideoAssetRec
                    {
                        VideoId = v.Id, AssetType = "page_archive", OriginalUrl = v.CanonicalUrl, MimeType = "text/html",
                        SourceType = "page_snapshot", AcquisitionMethod = "browser_download", PermissionStatus = "Unknown",
                        LicenseInfo = "page HTML snapshot for evidence only; media not downloaded"
                    });
            }
            catch (Exception ex) { Log.Warn("存档资产登记失败：" + ex.Message); }
        }

        // 手动登记证据：人工考古发现（CDX 时间戳、协议条款摘录、接口探测结论等）进入证据链，
        // 与自动抓取的证据同等对待（自动 CapturedAt + ContentHash），导出报告会带上
        void HandleVideoEvidenceAdd(HttpListenerContext ctx)
        {
            var store = VideoDb();
            if (!store.Ready) { SendJson(ctx, new { ok = false, message = "视频库不可用：" + (store.LastError ?? "") }, 500); return; }
            var d = Json.Obj(Body(ctx)) ?? new Dictionary<string, object>();
            var id = Json.S(d, "videoId").Trim();
            var v = store.Load(id);
            if (v == null) { SendJson(ctx, new { ok = false, message = "未找到该视频" }, 404); return; }
            var type = Json.S(d, "evidenceType").Trim();
            if (type.Length == 0) type = "manual_observation";
            var notes = Json.S(d, "notes").Trim();
            if (notes.Length == 0) { SendJson(ctx, new { ok = false, message = "证据说明不能为空" }, 400); return; }
            var ev = new VideoEvidenceRec
            {
                VideoId = v.Id, EvidenceType = type, SourceUrl = Json.S(d, "sourceUrl").Trim(), SourcePlatform = "manual",
                CapturedAt = Json.S(d, "capturedAt").Trim(), Notes = notes, Reliability = "manual_entry"
            };
            store.AddEvidence(ev);
            SendJson(ctx, new { ok = true, evidence = EvidenceJson(ev) });
        }

        // GET /api/video/notable：内置知名考古案例列表（说明 + 链接入口）
        void HandleVideoNotable(HttpListenerContext ctx)
        {
            var list = new List<object>();
            foreach (var c in NotableCase.All()) list.Add(c.ToJson());
            SendJson(ctx, new { ok = true, cases = list });
        }

        // POST /api/video/import_notable {id}：把案例的全部链接导入视频库，
        // 并把案例说明以 case_note 证据挂到每条导入记录上（sourceUrl=notable:<id> 去重，重复导入不重复挂）
        async Task HandleVideoNotableImport(HttpListenerContext ctx)
        {
            try
            {
                var d = Json.Obj(Body(ctx)) ?? new Dictionary<string, object>();
                var c = NotableCase.Find(Json.S(d, "id").Trim());
                if (c == null) { SendJson(ctx, new { ok = false, message = "未找到该案例" }, 404); return; }
                var store = VideoDb();
                if (!store.Ready) { SendJson(ctx, new { ok = false, message = "视频库不可用：" + (store.LastError ?? "") }, 500); return; }
                var results = new List<object>();
                foreach (var l in c.Links)
                {
                    ImportOutcome o;
                    try { o = ImportOneUrl(store, l[1]); }
                    catch (Exception ex) { o = new ImportOutcome { Url = l[1], Message = ex.Message }; }
                    if (o.Ok && !string.IsNullOrEmpty(o.Id) && !store.HasEvidence(o.Id, "case_note", "notable:" + c.Id))
                    {
                        store.AddEvidence(new VideoEvidenceRec
                        {
                            VideoId = o.Id, EvidenceType = "case_note", SourceUrl = "notable:" + c.Id, SourcePlatform = "builtin",
                            CapturedAt = "", Notes = "知名案例《" + c.Title + "》：" + c.Summary, Reliability = "curated"
                        });
                    }
                    results.Add(new { url = l[1], label = l[0], ok = o.Ok, id = o.Id, title = o.Title, platform = o.Platform, status = o.Status, message = o.Message });
                    await Task.Delay(200).ConfigureAwait(false);
                }
                SendJson(ctx, new { ok = true, results = results });
            }
            catch (Exception ex) { SendJson(ctx, new { ok = false, message = ex.Message }, 500); }
        }

        // ---- 媒体下载（捆绑 yt-dlp）----
        // 用户主动点击：把还在线的视频本体抓成本地文件——页面壳/缩略图不是内容本身，
        // 视频消失后，本地文件 + sha256 才是最强的存在证明。文件落 <data>/media/<videoId>.<ext>，
        // 登记 Asset（sha256/fileSize）+ media_saved 证据；单任务串行，完成状态走 /api/video/media/status 轮询
        sealed class MediaJob
        {
            public string VideoId = "", State = "running", Error = "", File = "", Sha256 = "";
            public long Size;
        }
        static readonly object _mediaGate = new object();
        static MediaJob _mediaJob;

        void HandleVideoMediaDownload(HttpListenerContext ctx)
        {
            var d = Json.Obj(Body(ctx)) ?? new Dictionary<string, object>();
            var id = Json.S(d, "id").Trim();
            var store = VideoDb();
            if (!store.Ready) { SendJson(ctx, new { ok = false, message = "视频库不可用" }, 500); return; }
            var v = store.Load(id);
            if (v == null) { SendJson(ctx, new { ok = false, message = "未找到该视频" }, 404); return; }
            // Day 3 许可闸门：许可不明确或受限时，绝不自动下载媒体文件
            if (!VideoModel.MayAutoDownload(v.LicenseStatus))
            {
                SendJson(ctx, new { ok = false, message = "许可状态为 " + v.LicenseStatus + "，不明确或受限：不得自动下载媒体文件；请先在导入/复查时明确许可" }, 403);
                return;
            }
            var exe = YtDlp.Resolve();
            if (exe == null) { SendJson(ctx, new { ok = false, message = "未找到 yt-dlp.exe（安装目录缺失且未设置 SHIDANG_YTDLP）" }, 400); return; }
            lock (_mediaGate)
            {
                if (_mediaJob != null && _mediaJob.State == "running")
                {
                    SendJson(ctx, new { ok = false, message = "已有下载任务进行中，请稍候" }, 409);
                    return;
                }
                _mediaJob = new MediaJob { VideoId = id };
            }
            var mediaDir = Path.Combine(_dataDir, "media");
            var snapshot = v;
            Task.Run(() => RunMediaDownload(exe, mediaDir, snapshot));
            SendJson(ctx, new { ok = true, state = "running", videoId = id });
        }

        void RunMediaDownload(string exe, string mediaDir, VideoRec v)
        {
            MediaJob job;
            lock (_mediaGate) { job = _mediaJob; }
            try
            {
                // AUD-001：传给 yt-dlp 的地址先净化，非法即拒绝——绝不让用户/第三方文本拼进命令行
                string dlUrl;
                if (!VideoLinks.TrySanitizeMediaUrl(v.CanonicalUrl, out dlUrl))
                    throw new Exception("视频链接不合法（仅允许 http/https 且不含空白/引号的地址），已拒绝调用 yt-dlp");
                Directory.CreateDirectory(mediaDir);
                var tpl = Path.Combine(mediaDir, v.Id + ".%(ext)s");
                // DASH 站点（B站等）无 ffmpeg 无法合流：有 ffmpeg 取音视频全量合 mp4；
                // 没有则退而取单文件/无声视频流——保存能力不因缺 ffmpeg 归零，但证据注释如实说明
                var ffmpeg = YtDlp.ResolveFfmpeg();
                string fmtArgs;
                if (ffmpeg != null)
                    fmtArgs = "-f \"bv*+ba/b\" --merge-output-format mp4 --ffmpeg-location \"" + ffmpeg + "\"";
                else
                    fmtArgs = "-f \"b/bv*[ext=mp4]/bv*\"";
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "--no-playlist " + fmtArgs + " --socket-timeout 30 -o \"" + tpl + "\" \"" + dlUrl + "\"",
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    var so = p.StandardOutput.ReadToEndAsync();
                    var se = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(600000)) { try { p.Kill(); } catch { } throw new Exception("下载超时（10 分钟）"); }
                    if (p.ExitCode != 0) throw new Exception("yt-dlp 退出码 " + p.ExitCode + "：" + se.Result.Trim());
                }
                var files = Directory.GetFiles(mediaDir, v.Id + ".*");
                if (files.Length == 0) throw new Exception("yt-dlp 未产出文件");
                Array.Sort(files, (a, b) => new FileInfo(b).Length.CompareTo(new FileInfo(a).Length));
                var file = files[0];
                var fi = new FileInfo(file);
                string sha;
                using (var fs = File.OpenRead(file))
                using (var h = System.Security.Cryptography.SHA256.Create())
                    sha = BitConverter.ToString(h.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                job.File = file; job.Size = fi.Length; job.Sha256 = sha;

                var mediaNote = "媒体文件已保存：" + Path.GetFileName(file) + "（" + fi.Length + " 字节，sha256 " + sha.Substring(0, 16) + "…，用户主动下载，yt-dlp）"
                    + (ffmpeg != null ? "" : "；本机无 ffmpeg，DASH 流未能合流——可能为无声视频流，装 ffmpeg.exe 到安装目录后重下可保全量");
                var store = VideoDb();
                if (!store.HasAsset(v.Id, "Media", v.CanonicalUrl))
                {
                    store.AddAsset(new VideoAssetRec
                    {
                        VideoId = v.Id, AssetType = "Media", OriginalUrl = v.CanonicalUrl, FilePath = file,
                        MimeType = file.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ? "video/mp4" : "video/webm",
                        FileSize = fi.Length, SHA256 = sha, SourceType = "platform",
                        AcquisitionMethod = "yt-dlp", AcquiredAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                        PermissionStatus = "UserRequested"
                    });
                }
                if (!store.HasEvidence(v.Id, "media_saved", "media:" + sha))
                {
                    store.AddEvidence(new VideoEvidenceRec
                    {
                        VideoId = v.Id, EvidenceType = "media_saved", SourceUrl = "media:" + sha, SourcePlatform = "yt-dlp",
                        CapturedAt = "", Notes = mediaNote, Reliability = "local_copy"
                    });
                }
                lock (_mediaGate) job.State = "done";
            }
            catch (Exception ex)
            {
                job.Error = ex.Message;
                Log.Warn("媒体下载失败（" + v.Id + "）：" + ex.Message);
                lock (_mediaGate) job.State = "error";
            }
        }

        // GET /api/video/media/status：当前媒体下载任务状态（idle/running/done/error）
        void HandleVideoMediaStatus(HttpListenerContext ctx)
        {
            lock (_mediaGate)
            {
                var j = _mediaJob;
                if (j == null) { SendJson(ctx, new { ok = true, state = "idle" }); return; }
                SendJson(ctx, new
                {
                    ok = true,
                    state = j.State,
                    videoId = j.VideoId,
                    file = j.File.Length > 0 ? Path.GetFileName(j.File) : (string)null,
                    size = j.Size,
                    sha256 = j.Sha256.Length > 0 ? j.Sha256 : (string)null,
                    error = j.Error.Length > 0 ? j.Error : (string)null
                });
            }
        }

        // CCTV 官网「栏目大全」：频道/分类/首字母三维筛选 + 栏目名搜索
        void HandleCctvColumns(HttpListenerContext ctx)
        {
            try
            {
                var q = QS(ctx, "q").Trim();
                var channel = QS(ctx, "channel").Trim();
                var category = QS(ctx, "category").Trim();
                var letter = QS(ctx, "letter").Trim().ToUpperInvariant();
                int page = Math.Max(1, Math.Min(20, int.TryParse(QS(ctx, "page"), out var pg) ? pg : 1));
                if (channel.Length > 0 && !CctvCatalog.Channels.Any(c => c.StartsWith(channel + "|", StringComparison.Ordinal))) channel = "";
                if (category.Length > 0 && Array.IndexOf(CctvCatalog.Categories, category) < 0) category = "";
                if (letter.Length > 0 && !(letter.Length == 1 && letter[0] >= 'A' && letter[0] <= 'Z')) letter = "";

                var items = new List<Dictionary<string, object>>();
                int total = 0;
                if (q.Length > 0)
                {
                    // 官方接口不提供栏目名关键词检索，翻页取全量栏目后在服务端过滤（350 条 ≈ 18 页，上限 20 页）
                    for (var p = 1; p <= 20; p++)
                    {
                        var json = CctvCatalog.Fetch(letter, category, channel, p, 20);
                        int found;
                        var batch = CctvCatalog.Parse(json, out found);
                        total = found;
                        if (batch.Count == 0) break;
                        foreach (var it in batch)
                            if (it["name"].ToString().IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                                || it["brief"].ToString().IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                                || it["channel"].ToString().IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                                items.Add(it);
                    }
                }
                else
                {
                    var json = CctvCatalog.Fetch(letter, category, channel, page, 20);
                    items = CctvCatalog.Parse(json, out total);
                }
                SendJson(ctx, new
                {
                    ok = true, total = total, page = page, pageSize = 20, q = q,
                    channel = channel, category = category, letter = letter,
                    channels = CctvCatalog.Channels.Select(c => { var p = c.Split('|'); return new { id = p[0], name = p[1] }; }).ToList(),
                    categories = CctvCatalog.Categories,
                    items = items
                });
            }
            catch (Exception ex) { SendJson(ctx, new { ok = false, message = ex.Message }, 500); }
        }

        // 失传媒体中文维基：全文检索（正文/标题/标签/作者/日期），失败降级 sitemap 索引
        void HandleLostMediaSearch(HttpListenerContext ctx)
        {
            try
            {
                var q = QS(ctx, "q").Trim();
                int page = Math.Max(1, Math.Min(200, int.TryParse(QS(ctx, "page"), out var pg) ? pg : 1));
                int size = Math.Max(1, Math.Min(60, int.TryParse(QS(ctx, "pageSize"), out var ps) ? ps : 24));
                int total;
                string source;
                var items = LostMediaWiki.Search(q, page, size, QS(ctx, "tags"), QS(ctx, "author"),
                    QS(ctx, "datefrom"), QS(ctx, "dateto"), out total, out source, QS(ctx, "sort"));
                SendJson(ctx, new { ok = true, total = total, page = page, pageSize = size, q = q, source = source, items = items });
            }
            catch (Exception ex) { SendJson(ctx, new { ok = false, message = ex.Message }, 500); }
        }

        // 失传媒体中文维基：标签云导航（状态 / 类型 / 地区 / 题材）
        void HandleLostMediaTags(HttpListenerContext ctx)
        {
            try { SendJson(ctx, new { ok = true, groups = LostMediaWiki.Tags() }); }
            catch (Exception ex) { SendJson(ctx, new { ok = false, message = ex.Message }, 500); }
        }

        // 失传媒体中文维基：条目详情 + 正文中的视频链接（按平台分组 + 本地库比对）
        void HandleLostMediaEntry(HttpListenerContext ctx)
        {
            try
            {
                var slug = QS(ctx, "slug").Trim();
                var entry = LostMediaWiki.Entry(slug);
                if (entry == null) { SendJson(ctx, new { ok = false, message = "条目不存在或读取失败" }, 404); return; }
                var links = entry.ContainsKey("links") ? entry["links"] as List<string> : null;
                var cross = LostMediaWiki.CrossCheck(links, VideoDb());
                SendJson(ctx, new { ok = true, entry = entry, cross = cross,
                    watched = LmWatchLoad().Any(w => w["slug"].ToString() == slug) });
            }
            catch (Exception ex) { SendJson(ctx, new { ok = false, message = ex.Message }, 500); }
        }

        // 失传媒体条目链接与本地视频库交叉比对（纯本地零流量）
        void HandleLostMediaCrossCheck(HttpListenerContext ctx)
        {
            try
            {
                var d = Json.Obj(Body(ctx));
                var arr = d == null ? null : Json.A(d, "links");
                var links = new List<string>();
                if (arr != null) foreach (var o in arr) { var s = o as string; if (!string.IsNullOrWhiteSpace(s)) links.Add(s); }
                SendJson(ctx, new { ok = true, items = LostMediaWiki.CrossCheck(links, VideoDb()) });
            }
            catch (Exception ex) { SendJson(ctx, new { ok = false, message = ex.Message }, 500); }
        }

        string LmWatchPath() { return Path.Combine(_dataDir, "lostmedia-watch.json"); }

        List<Dictionary<string, object>> LmWatchLoad()
        {
            try
            {
                var path = LmWatchPath();
                if (!File.Exists(path)) return new List<Dictionary<string, object>>();
                var root = Json.Obj(File.ReadAllText(path, Encoding.UTF8));
                var arr = root == null ? null : Json.A(root, "items");
                var list = new List<Dictionary<string, object>>();
                if (arr != null) foreach (var o in arr) { var d = Json.D(o); if (d != null) list.Add(d); }
                return list;
            }
            catch { return new List<Dictionary<string, object>>(); }
        }

        void LmWatchSave(List<Dictionary<string, object>> list)
        {
            ConfigStore.AtomicWrite(LmWatchPath(), Json.Encode(new { items = list }));
        }

        // 关注清单 / 待复核队列：本地存储，不消耗维基带宽
        void HandleLostMediaWatch(HttpListenerContext ctx)
        {
            try
            {
                var list = LmWatchLoad();
                var method = ctx.Request.HttpMethod.ToUpperInvariant();
                if (method == "GET") { SendJson(ctx, new { ok = true, items = list }); return; }
                var d = Json.Obj(Body(ctx));
                if (d == null) { SendJson(ctx, new { ok = false, message = "请求体无效" }, 400); return; }
                var slug = Json.S(d, "slug").Trim();
                if (!LostMediaWiki.ValidSlug(slug)) { SendJson(ctx, new { ok = false, message = "无效条目 slug" }, 400); return; }
                var existing = list.FirstOrDefault(w => w.ContainsKey("slug") && w["slug"].ToString() == slug);
                if (method == "DELETE" || Json.S(d, "del") == "1")
                {
                    if (existing != null) { list.Remove(existing); LmWatchSave(list); }
                    SendJson(ctx, new { ok = true, watched = false, items = list }); return;
                }
                var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                if (existing == null)
                {
                    existing = new Dictionary<string, object>
                    {
                        { "slug", slug }, { "title", Json.S(d, "title") }, { "url", "https://lostmedia.wikidot.com/" + slug },
                        { "note", Json.S(d, "note") }, { "state", Json.S(d, "state") == "" ? "待复核" : Json.S(d, "state") },
                        { "addedAt", now }, { "checkedAt", "" }
                    };
                    list.Insert(0, existing);
                }
                else
                {
                    if (d.ContainsKey("note")) existing["note"] = Json.S(d, "note");
                    if (d.ContainsKey("state")) existing["state"] = Json.S(d, "state");
                    if (Json.S(d, "check") == "1") existing["checkedAt"] = now;
                }
                LmWatchSave(list);
                SendJson(ctx, new { ok = true, watched = true, items = list });
            }
            catch (Exception ex) { SendJson(ctx, new { ok = false, message = ex.Message }, 500); }
        }

        // 搜索公开可搜的 Provider（目前：Internet Archive 馆藏视频）
        async Task HandleVideoSearch(HttpListenerContext ctx)
        {
            var q = QS(ctx, "q").Trim();
            var platform = QS(ctx, "platform", "all").Trim().ToLowerInvariant();
            int page = Math.Max(1, QI(ctx, "page", 1));
            int size = Math.Max(1, Math.Min(50, QI(ctx, "pageSize", 20)));
            if (q.Length == 0) { SendJson(ctx, new { ok = true, total = 0, page = page, pageSize = size, items = new object[0], notice = (string)null }); return; }

            var store = VideoDb();
            var items = new List<object>();
            int total = 0;
            string notice = null;

            var wantIa = platform == "all" || platform == "ia" || platform == "internetarchive" || platform.Length == 0;
            if (wantIa)
            {
                try
                {
                    var f = new Filter { Mediatype = "movies" };
                    var sr = await _ia.SearchAsync(q, "metadata", page, size, "downloads:desc", f, CancellationToken.None).ConfigureAwait(false);
                    if (sr != null)
                    {
                        total += sr.Total;
                        if (sr.Failed && string.IsNullOrEmpty(notice)) notice = "Internet Archive 检索失败";
                        foreach (var h in sr.Items)
                        {
                            var inLib = store.Ready ? store.FindByPlatform("internetarchive", h.Id) : null;
                            items.Add(new
                            {
                                provider = "ia",
                                platform = "internetarchive",
                                platformVideoId = h.Id,
                                canonicalUrl = "https://archive.org/details/" + h.Id,
                                title = h.Title, creatorName = h.Creator, publishedAt = h.Year,
                                durationSeconds = 0, description = h.Snippet,
                                thumbnailUrl = "https://archive.org/services/img/" + h.Id,
                                inLibrary = inLib != null, libraryId = inLib != null ? inLib.Id : null
                            });
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("IA 视频检索失败：" + ex.Message);
                    notice = "Internet Archive 检索失败：" + ex.Message;
                }
            }

            // 央视网节目库（官方源，中文影像最高珍贵度馆藏）：all 模式与 IA 并列，失败降级不遮蔽 IA 结果
            if (platform == "all" || platform == "cctv")
            {
                try
                {
                    var cc = SearchCctv(q, page, size, store);
                    total += Math.Min(cc.Total, CctvMaxPage * 20);
                    if (cc.Capped)
                        notice = "央视网接口最多返回前 " + CctvMaxPage + " 页（600 条），第 " + page
                            + " 页无更多结果；请用更具体的关键词、时段或栏目切分检索。";
                    else if (!string.IsNullOrEmpty(cc.Error) && string.IsNullOrEmpty(notice)) notice = cc.Error;
                    items.AddRange(cc.Items);
                }
                catch (Exception ex)
                {
                    Log.Warn("CCTV 检索失败：" + ex.Message);
                    if (string.IsNullOrEmpty(notice)) notice = "央视网检索失败：" + ex.Message;
                }
            }
            SendJson(ctx, new { ok = true, total = total, page = page, pageSize = size, items = items, notice = notice });
        }

        sealed class CctvResult { public int Total; public List<object> Items = new List<object>(); public string Error; public bool Capped; }

        // 央视网 ifsearch 实测硬上限：page 1..30 有效，page>=31 静默重复第 1 页（每页 20 条 = 600 条）
        internal const int CctvMaxPage = 30;

        // 检索央视网节目库（search.cctv.com ifsearch，官方公开接口）：
        // 条目含 VIDE 详情页链接/标题/频道/封面/时长/发布时间；导入后走 cctv 分支做状态检查
        CctvResult SearchCctv(string q, int page, int size, VideoStore store)
        {
            var res = new CctvResult();
            if (page > CctvMaxPage) { res.Capped = true; res.Total = CctvMaxPage * 20; return res; }
            var url = "https://search.cctv.com/ifsearch.php?page=" + page.ToString(CultureInfo.InvariantCulture)
                + "&qtext=" + Uri.EscapeDataString(q)
                + "&type=video&sort=relevance&pageSize=" + size.ToString(CultureInfo.InvariantCulture);
            var r = VideoMeta.HttpGet(url, 12000);
            if (r.StartsWith("ERR|")) { res.Error = "央视网检索失败（网络）"; return res; }
            var sep = r.IndexOf('|');
            if (sep <= 0 || r.Substring(0, sep) != "200") { res.Error = "央视网检索失败：HTTP " + (sep > 0 ? r.Substring(0, sep) : "?"); return res; }
            var root = Json.Obj(r.Substring(sep + 1));
            if (root == null) { res.Error = "央视网返回无法解析"; return res; }
            res.Total = Json.I(root, "total");
            var list = Json.A(root, "list") ?? new object[0];
            foreach (var it in list)
            {
                // 该接口忽略 pagesize 参数固定返回 20 条，按请求 size 截断，避免 all 模式下 CCTV 挤掉 IA 结果
                if (res.Items.Count >= size) break;
                var d = Json.D(it);
                if (d == null) continue;
                var urllink = Json.S(d, "urllink");
                var m = Regex.Match(urllink, @"(VIDE[A-Za-z0-9]+)\.shtml", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                var vid = m.Groups[1].Value;
                var title = Regex.Replace(Json.S(d, "all_title"), "</?font[^>]*>", "");
                var inLib = store.Ready ? store.FindByPlatform("cctv", vid) : null;
                res.Items.Add(new
                {
                    provider = "cctv",
                    platform = "cctv",
                    platformVideoId = vid,
                    canonicalUrl = urllink,
                    title = title,
                    creatorName = Json.S(d, "channel"),
                    publishedAt = Json.S(d, "uploadtime"),
                    durationSeconds = Json.I(d, "durations"),
                    description = "",
                    thumbnailUrl = Json.S(d, "imglink"),
                    inLibrary = inLib != null, libraryId = inLib != null ? inLib.Id : null
                });
            }
            return res;
        }

        void HandleVideoList(HttpListenerContext ctx)
        {
            var store = VideoDb();
            if (!store.Ready) { SendJson(ctx, new { ok = false, message = "视频库不可用：" + (store.LastError ?? "winsqlite3.dll 缺失") }, 500); return; }
            var q = QS(ctx, "q").Trim();
            int page = Math.Max(1, QI(ctx, "page", 1));
            int size = Math.Max(1, Math.Min(50, QI(ctx, "pageSize", 20)));
            int total;
            var items = store.List(q, page, size, out total);
            SendJson(ctx, new { ok = true, total = total, page = page, pageSize = size, items = items.Select(VideoJson).ToList() });
        }

        static object EvidenceJson(VideoEvidenceRec e)
        {
            return new
            {
                id = e.Id, videoId = e.VideoId, evidenceType = e.EvidenceType, sourceUrl = e.SourceUrl,
                sourcePlatform = e.SourcePlatform, capturedAt = e.CapturedAt, observedAt = e.ObservedAt,
                contentHash = e.ContentHash, notes = e.Notes, reliability = e.Reliability
            };
        }

        static object AvailabilityJson(VideoAvailabilityRec a)
        {
            return new
            {
                id = a.Id, videoId = a.VideoId, status = a.Status, checkedAt = a.CheckedAt,
                checkMethod = a.CheckMethod, region = a.Region, evidenceId = a.EvidenceId, errorCode = a.ErrorCode
            };
        }

        static object AssetJson(VideoAssetRec a)
        {
            return new
            {
                id = a.Id, videoId = a.VideoId, assetType = a.AssetType,
                // 只暴露文件名，不泄露本机目录结构（详情/导出可能被分享）
                filePath = string.IsNullOrEmpty(a.FilePath) ? "" : Path.GetFileName(a.FilePath),
                originalUrl = a.OriginalUrl, mimeType = a.MimeType, fileSize = a.FileSize, sha256 = a.SHA256,
                sourceType = a.SourceType, licenseInfo = a.LicenseInfo, acquisitionMethod = a.AcquisitionMethod,
                acquiredAt = a.AcquiredAt, permissionStatus = a.PermissionStatus
            };
        }

        void HandleVideoDetail(HttpListenerContext ctx)
        {
            var store = VideoDb();
            if (!store.Ready) { SendJson(ctx, new { ok = false, message = "视频库不可用" }, 500); return; }
            var id = QS(ctx, "id").Trim();
            var v = store.Load(id);
            if (v == null) { SendJson(ctx, new { ok = false, message = "未找到该视频" }, 404); return; }
            SendJson(ctx, new
            {
                ok = true,
                video = VideoJson(v),
                availability = store.AvailabilityHistory(v.Id).Select(AvailabilityJson).ToList(),
                evidence = store.EvidenceList(v.Id).Select(EvidenceJson).ToList(),
                assets = store.Assets(v.Id).Select(AssetJson).ToList(),
                ytdlp = YtDlp.Resolve() != null
            });
        }

        // 知名考古案例：对已被反复考古过的视频/网站，内置已验证的结论摘要与链接入口。
        // 结论只写一手核查过的事实与待办，不预测；链接是入口不是答案。新增案例往 All() 里加
        internal sealed class NotableCase
        {
            public string Id = "", Title = "", Tags = "", Summary = "";
            public List<string[]> Links = new List<string[]>(); // 每条 {标签, URL}

            public object ToJson()
            {
                var ls = new List<object>();
                foreach (var l in Links) ls.Add(new { label = l[0], url = l[1] });
                return new { id = Id, title = Title, tags = Tags, summary = Summary, links = ls };
            }

            public static List<NotableCase> All()
            {
                return new List<NotableCase>
                {
                    new NotableCase
                    {
                        Id = "bilibili-av1", Title = "B站 av1《【公告】》", Tags = "B站 · 失传媒体 · 进行中",
                        Summary = "官方公告视频，发布 2009-09-09 09:09:09（比 av7 晚 75 天，时间戳系有意安排）。现状 62002「稿件不可见」（非 -404），评论 API 12002 关闭，弹幕池 1.xml 存在但已关闭。三个域名时代快照内容一致：2010-12-10（bilibili.us 最早）、2012-02-20（bilibili.tv）、2014-09-10（bilibili.com），count 接口泄漏 UP 主 mid=492（现名 ANA）。可用→不可见的翻转发生在 2014-09 ~ 2023-12 之间，精确日期待二分。待办：archive.org 的 count 接口（aid=1）、reply API（oid=1）、2010 快照页里的外部视频源链接（B站早年不存视频）。",
                        Links =
                        {
                            new []{"av1 页面", "https://www.bilibili.com/video/av1"},
                            new []{"av7 现存最早稿件（碧诗，2009-06-26 建站当天）", "https://www.bilibili.com/video/av7"},
                            new []{"UP 主 mid=492 空间", "https://space.bilibili.com/492"},
                        }
                    },
                    new NotableCase
                    {
                        Id = "tudou-prehistory", Title = "土豆网域名史前", Tags = "网站考古 · 域名史前 · 已闭环",
                        Summary = "tudou.com 首抓 2004-07-27 是域名投资论坛「土豆在线」→ 2005-01-26 美食网 → 2006-03-28 Discuz 论坛「土豆网社区」→ 2006-07-05 改名「土豆社区」→ 2006-08-03 前后视频站迁入。toodou.com 2004-11-19 已有页面（音频播客站「填满IPOD」）；2005-04-15 官宣日 tudou.com 仍是美食站；2005-10-01 快照含「每个人都是生活的导演」等截图特征。该域名史前链路全网检索零命中，本档案为首份系统整理。提醒：h5 播放器对正常 vid 也会 302 到 y404，302 目标不能当删除信号。",
                        Links =
                        {
                            new []{"tudou.com 主页", "https://www.tudou.com/"},
                            new []{"toodou.com 前身（2004 音频播客站）", "http://www.toodou.com/"},
                        }
                    },
                    new NotableCase
                    {
                        Id = "tudou-niu1niu", Title = "niu1niu（扭扭）账号考古", Tags = "土豆 · 用户考古 · 已恢复",
                        Summary = "2006 年上海闸北播客用户，38 个节目。用户页 Wayback 存 6 次、节目页 Iab5X_ehnkE 存 10 次（2006~2012）。显示名「扭扭」，女；已从快照提取 8 条节目标题（如《黄圣依现场宣布退出〈舞林大会〉》2006-10-19）。今日 8 个节目 URL 全部落回首页壳，Wayback 快照是唯一可考来源。",
                        Links =
                        {
                            new []{"用户页", "https://www.tudou.com/home/niu1niu"},
                            new []{"节目页", "https://www.tudou.com/programs/view/Iab5X_ehnkE/"},
                        }
                    },
                    new NotableCase
                    {
                        Id = "youku-id-system", Title = "优酷 ID 体系与注销号", Tags = "优酷 · 机制说明 · 实测",
                        Summary = "数字 ID 是本体：id_XMjQ4Mzc2NDI4 解码得 248376428，×4=993505712；首位映射 0-3→M、4-7→N、8-9→O；非 4 倍数样本解码向下取整。注销号案例 null_337975093：4×uid=1351900372 的作者空间已 404（profile_status_error），但视频页源码与粉丝数原样留存——身份层已清、内容层留存，外部无法区分注销/封禁/僵尸清理。本软件导入框直接粘贴 id_XM… 即可解析。",
                        Links =
                        {
                            new []{"示例视频页（伪装 ID）", "https://v.youku.com/v_show/id_XMjQ4Mzc2NDI4.html"},
                        }
                    },
                };
            }

            public static NotableCase Find(string id)
            {
                if (string.IsNullOrEmpty(id)) return null;
                foreach (var c in All()) if (c.Id == id) return c;
                return null;
            }
        }

        internal sealed class ImportOutcome
        {
            public bool Ok;
            public string Message = "";
            public string Id = "";
            public string Title = "";
            public string Platform = "";
            public string Status = "";
            public string Url = "";
        }

        // 导入单条链接（同步）：解析（自动提取分享文本中的网址）→ 短链展开 → 抓元数据 → 入库 → 登记证据/资产
        ImportOutcome ImportOneUrl(VideoStore store, string url)
        {
            var o = new ImportOutcome { Url = url };
            if (string.IsNullOrWhiteSpace(url)) { o.Message = "链接为空"; return o; }
            string platform, vid, canonical;
            if (!VideoLinks.TryParse(url, out platform, out vid, out canonical)) { o.Message = "无法解析链接"; return o; }
            // 分享短链（b23.tv / v.douyin.com 等）展开成正式页再解析；展开失败保持原样（web 兜底，诚实入库）
            if (platform == "web" && VideoLinks.IsShareShortLink(canonical))
            {
                var final = VideoMeta.ResolveRedirect(canonical, 10000);
                string p2, v2, c2;
                if (!string.IsNullOrEmpty(final) && VideoLinks.TryParse(final, out p2, out v2, out c2) && p2 != "web")
                {
                    platform = p2; vid = v2; canonical = c2;
                }
            }
            var meta = VideoMeta.Fetch(platform, vid, canonical);
            var rec = store.Upsert(new VideoRec
            {
                Platform = platform, PlatformVideoId = vid, CanonicalUrl = canonical,
                Title = meta.Title, Description = meta.Description, CreatorName = meta.CreatorName,
                CreatorId = meta.CreatorId, PublishedAt = meta.PublishedAt, DurationSeconds = meta.DurationSeconds
            });
            store.AddEvidence(new VideoEvidenceRec
            {
                VideoId = rec.Id, EvidenceType = "page_url", SourceUrl = canonical, SourcePlatform = platform,
                CapturedAt = "", Notes = "用户导入链接（" + meta.Method + "）", Reliability = meta.Method == "" ? "user_input" : "platform_api"
            });
            if (meta.BiliPlusNote.Length > 0 && meta.BiliPlusUrl.Length > 0)
            {
                var beUrl = BiliPlusEvidenceUrl(meta.BiliPlusNote, meta.BiliPlusUrl);
                if (!store.HasEvidence(rec.Id, "api_probe", beUrl))
                    store.AddEvidence(new VideoEvidenceRec
                    {
                        VideoId = rec.Id, EvidenceType = "api_probe", SourceUrl = beUrl, SourcePlatform = "biliplus",
                        CapturedAt = "", Notes = meta.BiliPlusNote, Reliability = "third_party_cache"
                    });
            }
            if (!string.IsNullOrEmpty(meta.ThumbnailUrl) && !store.HasAsset(rec.Id, "Thumbnail", meta.ThumbnailUrl))
            {
                store.AddAsset(new VideoAssetRec
                {
                    VideoId = rec.Id, AssetType = "Thumbnail", OriginalUrl = meta.ThumbnailUrl, MimeType = "image/*",
                    SourceType = "platform_meta", LicenseInfo = "", AcquisitionMethod = "reference_only", PermissionStatus = "Unknown"
                });
            }
            var ev = new VideoEvidenceRec
            {
                VideoId = rec.Id, EvidenceType = "status_check", SourceUrl = canonical, SourcePlatform = platform,
                CapturedAt = "", Notes = "status=" + meta.Status + (meta.ErrorCode != "" ? " code=" + meta.ErrorCode : ""), Reliability = meta.Method
            };
            store.AddEvidence(ev);
            AddWaybackEvidence(store, rec.Id, canonical, platform);
            store.AddAvailability(rec.Id, meta.Status, meta.Method, meta.ErrorCode, ev.Id);
            var fresh = store.Load(rec.Id);
            o.Ok = true; o.Id = fresh.Id; o.Title = fresh.Title; o.Platform = fresh.Platform; o.Status = fresh.Status;
            return o;
        }

        async Task HandleVideoImport(HttpListenerContext ctx)
        {
            var store = VideoDb();
            if (!store.Ready) { SendJson(ctx, new { ok = false, message = "视频库不可用：" + (store.LastError ?? "") }, 500); return; }
            var d = Json.Obj(Body(ctx)) ?? new Dictionary<string, object>();
            var url = Json.S(d, "url").Trim();
            if (url.Length == 0) { SendJson(ctx, new { ok = false, message = "缺少链接" }, 400); return; }
            var o = await Task.Run(() => ImportOneUrl(store, url)).ConfigureAwait(false);
            if (!o.Ok) { SendJson(ctx, new { ok = false, message = o.Message }, 400); return; }
            var lic = Json.S(d, "licenseStatus");
            if (!string.IsNullOrEmpty(lic)) store.SetLicense(o.Id, lic);
            var tags = Json.S(d, "tags");
            if (!string.IsNullOrEmpty(tags))
            {
                var before = store.Load(o.Id);
                if (before != null) { before.Tags = tags; store.Upsert(before); }
            }
            var fresh = store.Load(o.Id);
            SendJson(ctx, new { ok = true, video = VideoJson(fresh), availability = store.AvailabilityHistory(o.Id).Select(AvailabilityJson).FirstOrDefault() });
        }

        // 批量导入：接受 urls 数组或 text 多行文本
        async Task HandleVideoImportMany(HttpListenerContext ctx)
        {
            var store = VideoDb();
            if (!store.Ready) { SendJson(ctx, new { ok = false, message = "视频库不可用：" + (store.LastError ?? "") }, 500); return; }
            var d = Json.Obj(Body(ctx)) ?? new Dictionary<string, object>();
            var urls = new List<string>();
            var text = Json.S(d, "text");
            if (!string.IsNullOrWhiteSpace(text))
            {
                foreach (var line in text.Replace("\r", "").Split('\n'))
                {
                    var t = line.Trim();
                    if (t.Length > 0 && !t.StartsWith("#", StringComparison.Ordinal)) urls.Add(t);
                }
            }
            else
            {
                var arr = Json.A(d, "urls");
                if (arr != null)
                    foreach (var x in arr)
                    {
                        var t = Convert.ToString(x).Trim();
                        if (t.Length > 0) urls.Add(t);
                    }
            }
            if (urls.Count == 0) { SendJson(ctx, new { ok = false, message = "没有可导入的链接" }, 400); return; }
            if (urls.Count > 50) urls = urls.GetRange(0, 50);

            var results = await Task.Run(async () =>
            {
                var list = new List<object>();
                for (int i = 0; i < urls.Count; i++)
                {
                    var u = urls[i];
                    ImportOutcome o;
                    try { o = ImportOneUrl(store, u); }
                    catch (Exception ex) { o = new ImportOutcome { Url = u, Message = ex.Message }; }
                    list.Add(new { url = u, ok = o.Ok, id = o.Id, title = o.Title, platform = o.Platform, status = o.Status, message = o.Message });
                    if (i < urls.Count - 1) await Task.Delay(200).ConfigureAwait(false); // 避免连续请求过快（异步等待，不占线程）
                }
                return list;
            }).ConfigureAwait(false);

            SendJson(ctx, new { ok = true, total = urls.Count, results = results });
        }


        // BiliPlus 证据去重键：按类别区分（恢复成功 / 无缓存 / 探测失败）。
        // 同类不刷屏；类别转换（如"无缓存"→"缓存出现"）会记新事件——这正是要留痕的
        static string BiliPlusEvidenceUrl(string note, string baseUrl)
        {
            if (note.StartsWith("BiliPlus 缓存恢复", StringComparison.Ordinal)) return baseUrl + "#recovered";
            if (note.StartsWith("BiliPlus 无缓存", StringComparison.Ordinal)) return baseUrl + "#nocache";
            return baseUrl + "#probe_error";
        }

        // 把 BiliPlus 恢复的元数据回填进库（只填空字段，不覆盖用户已有信息）
        void BackfillBiliPlusMeta(VideoStore store, string id, VideoMetaResult meta)
        {
            if (!meta.BiliPlusNote.StartsWith("BiliPlus 缓存恢复", StringComparison.Ordinal)) return;
            var cur = store.Load(id);
            if (cur == null) return;
            if (string.IsNullOrEmpty(cur.Title)) cur.Title = meta.Title;
            if (string.IsNullOrEmpty(cur.Description)) cur.Description = meta.Description;
            if (string.IsNullOrEmpty(cur.CreatorName)) cur.CreatorName = meta.CreatorName;
            if (string.IsNullOrEmpty(cur.CreatorId)) cur.CreatorId = meta.CreatorId;
            if (string.IsNullOrEmpty(cur.PublishedAt)) cur.PublishedAt = meta.PublishedAt;
            if (string.IsNullOrEmpty(cur.ThumbnailUrl)) cur.ThumbnailUrl = meta.ThumbnailUrl;
            store.Upsert(cur);
        }

        async Task HandleVideoCheck(HttpListenerContext ctx)
        {
            var store = VideoDb();
            if (!store.Ready) { SendJson(ctx, new { ok = false, message = "视频库不可用" }, 500); return; }
            var d = Json.Obj(Body(ctx)) ?? new Dictionary<string, object>();
            var id = Json.S(d, "id").Trim();
            var v = store.Load(id);
            if (v == null) { SendJson(ctx, new { ok = false, message = "未找到该视频" }, 404); return; }
            var lic = Json.S(d, "licenseStatus");
            if (!string.IsNullOrEmpty(lic)) store.SetLicense(v.Id, lic);
            var meta = await Task.Run(() => VideoMeta.Fetch(v.Platform, v.PlatformVideoId, v.CanonicalUrl)).ConfigureAwait(false);
            var ev = new VideoEvidenceRec
            {
                VideoId = v.Id, EvidenceType = "status_check", SourceUrl = v.CanonicalUrl, SourcePlatform = v.Platform,
                CapturedAt = "", Notes = "status=" + meta.Status + (meta.ErrorCode != "" ? " code=" + meta.ErrorCode : ""), Reliability = meta.Method
            };
            store.AddEvidence(ev);
            BackfillBiliPlusMeta(store, v.Id, meta);
            if (meta.BiliPlusNote.Length > 0 && meta.BiliPlusUrl.Length > 0)
            {
                var beUrl = BiliPlusEvidenceUrl(meta.BiliPlusNote, meta.BiliPlusUrl);
                if (!store.HasEvidence(v.Id, "api_probe", beUrl))
                    store.AddEvidence(new VideoEvidenceRec
                    {
                        VideoId = v.Id, EvidenceType = "api_probe", SourceUrl = beUrl, SourcePlatform = "biliplus",
                        CapturedAt = "", Notes = meta.BiliPlusNote, Reliability = "third_party_cache"
                    });
            }
            AddWaybackEvidence(store, v.Id, v.CanonicalUrl, v.Platform);
            var av = store.AddAvailability(v.Id, meta.Status, meta.Method, meta.ErrorCode, ev.Id);
            SendJson(ctx, new { ok = true, video = VideoJson(store.Load(v.Id)), availability = AvailabilityJson(av) });
        }

        static string CsvCell(string s)
        {
            if (s == null) s = "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            if (s.IndexOf(',') >= 0 || s.IndexOf('"') >= 0 || s.IndexOf(';') >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        // Markdown 单行安全：压平换行（防破坏列表/段落结构），行首 # 转义（防标题注入）
        static string MdLine(string s)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ");
            if (s.StartsWith("#")) s = "\\" + s;
            return s;
        }

        // 导出：format=json|csv|md，可选 id（单条）；带证据/资产/哈希清单
        void HandleVideoExport(HttpListenerContext ctx)
        {
            var store = VideoDb();
            if (!store.Ready) { SendJson(ctx, new { ok = false, message = "视频库不可用" }, 500); return; }
            var format = QS(ctx, "format", "json").Trim().ToLowerInvariant();
            var id = QS(ctx, "id").Trim();
            var ids = new List<string>();
            if (id.Length > 0)
            {
                if (store.Load(id) == null) { SendJson(ctx, new { ok = false, message = "未找到该视频" }, 404); return; }
                ids.Add(id);
            }
            else
            {
                int total;
                foreach (var v in store.List("", 1, 500, out total)) ids.Add(v.Id);
            }
            var videos = new List<VideoRec>();
            foreach (var vid in ids) { var v = store.Load(vid); if (v != null) videos.Add(v); }

            if (format == "csv")
            {
                var sb = new StringBuilder();
                sb.AppendLine("id,platform,platformVideoId,title,creatorName,publishedAt,durationSeconds,status,lastCheckedAt,evidenceCount,assetCount,canonicalUrl");
                foreach (var v in videos)
                    sb.AppendLine(string.Join(",", new[] {
                        CsvCell(v.Id), CsvCell(v.Platform), CsvCell(v.PlatformVideoId), CsvCell(v.Title),
                        CsvCell(v.CreatorName), CsvCell(v.PublishedAt), v.DurationSeconds.ToString(CultureInfo.InvariantCulture),
                        CsvCell(v.Status), CsvCell(v.LastCheckedAt),
                        v.EvidenceCount.ToString(CultureInfo.InvariantCulture), v.AssetCount.ToString(CultureInfo.InvariantCulture),
                        CsvCell(v.CanonicalUrl) }));
                SendText(ctx, sb.ToString(), "text/csv; charset=utf-8");
                return;
            }

            if (format == "md")
            {
                var sb = new StringBuilder();
                sb.AppendLine("# 拾档 · 视频考古报告");
                sb.AppendLine();
                sb.AppendLine("生成时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("条目数：" + videos.Count);
                sb.AppendLine();
                sb.AppendLine("> 说明：状态来自平台公开接口或页面 HTTP 响应；网络失败与 403 一律记为「未知」，不作为已删除的证据。");
                var n = 0;
                foreach (var v in videos)
                {
                    n++;
                    sb.AppendLine();
                    sb.AppendLine("## " + n + ". " + MdLine(string.IsNullOrEmpty(v.Title) ? v.PlatformVideoId : v.Title));
                    sb.AppendLine();
                    sb.AppendLine("- 平台：" + MdLine(v.Platform));
                    sb.AppendLine("- 链接：" + MdLine(v.CanonicalUrl));
                    if (!string.IsNullOrEmpty(v.CreatorName)) sb.AppendLine("- 作者：" + MdLine(v.CreatorName));
                    if (!string.IsNullOrEmpty(v.PublishedAt)) sb.AppendLine("- 发布时间：" + MdLine(v.PublishedAt));
                    if (v.DurationSeconds > 0) sb.AppendLine("- 时长：" + v.DurationSeconds + " 秒");
                    sb.AppendLine("- 当前状态：" + (string.IsNullOrEmpty(v.Status) ? "未检查" : v.Status) + (string.IsNullOrEmpty(v.LastCheckedAt) ? "" : ("（" + v.LastCheckedAt + "）")));
                    var evs = store.EvidenceList(v.Id);
                    if (evs.Count > 0)
                    {
                        sb.AppendLine();
                        sb.AppendLine("### 证据（" + evs.Count + "）");
                        foreach (var e in evs)
                            sb.AppendLine("- [" + MdLine(e.Reliability) + "] " + MdLine(e.CapturedAt) + " · " + MdLine(e.EvidenceType) + " · " + MdLine(e.Notes)
                                + (string.IsNullOrEmpty(e.ContentHash) ? "" : (" · hash=" + e.ContentHash))
                                + (string.IsNullOrEmpty(e.SourceUrl) ? "" : (" <" + MdLine(e.SourceUrl) + ">")));
                    }
                    var assets = store.Assets(v.Id);
                    if (assets.Count > 0)
                    {
                        sb.AppendLine();
                        sb.AppendLine("### 资料（" + assets.Count + "）");
                        foreach (var a in assets)
                            sb.AppendLine("- " + (a.AssetType ?? "") + " · 许可 " + (a.PermissionStatus ?? "") + " · " + (a.OriginalUrl ?? "") + (string.IsNullOrEmpty(a.SHA256) ? "" : (" · sha256=" + a.SHA256)));
                    }
                }
                SendText(ctx, sb.ToString(), "text/markdown; charset=utf-8");
                return;
            }

            // json：完整结构化
            var payload = new List<object>();
            foreach (var v in videos)
            {
                payload.Add(new
                {
                    video = VideoJson(v),
                    availability = store.AvailabilityHistory(v.Id).Select(AvailabilityJson).ToList(),
                    evidence = store.EvidenceList(v.Id).Select(EvidenceJson).ToList(),
                    assets = store.Assets(v.Id).Select(AssetJson).ToList()
                });
            }
            SendText(ctx, Json.Encode(new { ok = true, generatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), count = videos.Count, items = payload }), "application/json; charset=utf-8");
        }

        // 自检：不访问网络，验证链接解析 / CSV 转义 / 数据库写入与去重
        internal static int RunSelfTest(string[] args)
        {
            var dir = Path.Combine(Path.GetTempPath(), "shidang-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var lines = new List<string>();
            var fails = 0;
            Action<string, bool> check = delegate(string name, bool ok)
            {
                lines.Add((ok ? "PASS " : "FAIL ") + name);
                if (!ok) fails++;
            };
            try
            {
                Directory.CreateDirectory(dir);
                string p, v, c;
                check("parse youtube watch", VideoLinks.TryParse("https://www.youtube.com/watch?v=dQw4w9WgXcQ", out p, out v, out c) && p == "youtube" && v == "dQw4w9WgXcQ");
                check("parse youtu.be", VideoLinks.TryParse("https://youtu.be/dQw4w9WgXcQ", out p, out v, out c) && p == "youtube" && v == "dQw4w9WgXcQ");
                check("parse bilibili BV", VideoLinks.TryParse("https://www.bilibili.com/video/BV1GJ411x7h7", out p, out v, out c) && p == "bilibili" && v == "BV1GJ411x7h7");
                check("parse bilibili av", VideoLinks.TryParse("https://www.bilibili.com/video/av80433022", out p, out v, out c) && p == "bilibili" && v == "av80433022");
                check("parse vimeo", VideoLinks.TryParse("https://vimeo.com/123456789", out p, out v, out c) && p == "vimeo" && v == "123456789");
                check("parse archive.org", VideoLinks.TryParse("https://archive.org/details/scoundrel_or_tankman", out p, out v, out c) && p == "internetarchive" && v == "scoundrel_or_tankman");
                check("parse unknown -> web", VideoLinks.TryParse("https://example.com/page", out p, out v, out c) && p == "web" && v.Length > 0);
                check("parse junk rejected", !VideoLinks.TryParse("not-a-url", out p, out v, out c));
                // AUD-001 修复回归：交给 yt-dlp 的地址必须是纯 ASCII 单参数
                string mu;
                check("media url sanitize keeps https", VideoLinks.TrySanitizeMediaUrl("https://www.youtube.com/watch?v=dQw4w9WgXcQ", out mu) && mu == "https://www.youtube.com/watch?v=dQw4w9WgXcQ");
                check("media url neutralizes injection", VideoLinks.TrySanitizeMediaUrl("https://example.com/v \" --exec calc", out mu) && mu.IndexOf(' ') < 0 && mu.IndexOf('"') < 0 && mu.IndexOf('\\') < 0 && mu.StartsWith("https://example.com/v", StringComparison.Ordinal));
                check("media url rejects non-http schemes", !VideoLinks.TrySanitizeMediaUrl("file:///C:/Windows/win.ini", out mu) && !VideoLinks.TrySanitizeMediaUrl("ftp://example.com/a", out mu) && !VideoLinks.TrySanitizeMediaUrl("javascript:alert(1)", out mu));
                check("media url rejects userinfo", !VideoLinks.TrySanitizeMediaUrl("https://user:pass@example.com/x", out mu));
                check("media url rejects junk", !VideoLinks.TrySanitizeMediaUrl("not a url", out mu) && !VideoLinks.TrySanitizeMediaUrl("", out mu));
                check("parse youku url", VideoLinks.TryParse("https://v.youku.com/v_show/id_XMjQ4Mzc2NDI4.html", out p, out v, out c) && p == "youku" && v == "XMjQ4Mzc2NDI4");
                check("parse youku bare id", VideoLinks.TryParse("id_XMjQ4Mzc2NDI4", out p, out v, out c) && p == "youku" && v == "XMjQ4Mzc2NDI4" && c == "https://v.youku.com/v_show/id_XMjQ4Mzc2NDI4.html");
                check("parse youku plain number", VideoLinks.TryParse("id_62094107", out p, out v, out c) && p == "youku" && v == "62094107");
                check("parse youku not base64 num", !VideoLinks.TryParse("XZzz99999abcd", out p, out v, out c) || p != "youku");
                check("parse shared text with prefix", VideoLinks.TryParse("【高清】我的视频 https://v.youku.com/v_show/id_XMjQ4Mzc2NDI4.html 「来自抖音」", out p, out v, out c) && p == "youku" && v == "XMjQ4Mzc2NDI4");
                check("parse b23 short link as web", VideoLinks.TryParse("看看这个 https://b23.tv/BV1GJ411x7h7", out p, out v, out c) && p == "web" && c.Contains("b23.tv"));
                check("csv plain", CsvCell("abc") == "abc");
                check("csv comma", CsvCell("a,b") == "\"a,b\"");
                check("csv quote", CsvCell("a\"b") == "\"a\"\"b\"");
                check("csv semicolon", CsvCell("a;b") == "\"a;b\"");
                check("csv newline flattened", CsvCell("a\nb") == "a b");

                var store = new VideoStore(dir);
                check("store ready", store.Ready);
                if (!store.Ready)
                    lines.Add("  store error: " + store.LastError);
                else
                {
                    var rec = store.Upsert(new VideoRec { Platform = "youtube", PlatformVideoId = "abc12345678", CanonicalUrl = "https://www.youtube.com/watch?v=abc12345678", Title = "T1" });
                    check("store insert", rec != null && rec.Id.Length > 0);
                    var again = store.Upsert(new VideoRec { Platform = "youtube", PlatformVideoId = "abc12345678", CanonicalUrl = "https://www.youtube.com/watch?v=abc12345678", Title = "T1-updated" });
                    check("store dedupe same id", again != null && again.Id == rec.Id && again.Title == "T1-updated");
                    int total;
                    var all = store.List("", 1, 50, out total);
                    check("store list total 1", total == 1 && all.Count == 1);
                    // LIKE 通配符按字面匹配：q="%"（单字符）转义后只命中标题含字面 % 的行；
                    // 若未转义，"%" 是通配符会命中全部 2 条
                    var pct = store.Upsert(new VideoRec { Platform = "web", PlatformVideoId = "pct100", CanonicalUrl = "https://example.com/100%", Title = "100% sure" });
                    int pctTotal;
                    var pctHit = store.List("%", 1, 50, out pctTotal);
                    check("like escape percent", pctTotal == 1 && pctHit.Count == 1 && pctHit[0].Id == pct.Id);
                    store.AddEvidence(new VideoEvidenceRec { VideoId = rec.Id, EvidenceType = "page_url", SourceUrl = rec.CanonicalUrl, CapturedAt = "", Notes = "selftest", Reliability = "user_input" });
                    var evs = store.EvidenceList(rec.Id);
                    check("evidence roundtrip", evs.Count == 1 && evs[0].EvidenceType == "page_url" && evs[0].Notes == "selftest");
                    // 证据哈希自动计算（SHA-256 前 16 字节 = 32 个十六进制字符）
                    check("evidence content hash", evs.Count == 1 && evs[0].ContentHash.Length == 32);
                    check("has evidence", store.HasEvidence(rec.Id, "page_url", rec.CanonicalUrl));
                    store.AddAsset(new VideoAssetRec { VideoId = rec.Id, AssetType = "Thumbnail", OriginalUrl = "https://example.com/t.jpg", PermissionStatus = "Unknown" });
                    check("asset roundtrip", store.Assets(rec.Id).Count == 1);
                    check("has asset", store.HasAsset(rec.Id, "Thumbnail", "https://example.com/t.jpg"));
                    var av = store.AddAvailability(rec.Id, "Available", "oembed", "", "");
                    check("availability add", av != null && av.Status == "Available");
                    check("availability history", store.AvailabilityHistory(rec.Id).Count == 1);

                    // Day 3/4: unified model, migration, transactions, backup, FTS, integrity, dedup
                    check("model 9 statuses", VideoModel.AvailabilityStatuses.Length == 9 && VideoModel.IsAvailability("RegionBlocked") && !VideoModel.IsAvailability("Gone"));
                    check("model transient never deleted", VideoModel.NormalizeAvailability("Deleted", "429") == "Unknown"
                        && VideoModel.NormalizeAvailability("Deleted", "404") == "Deleted" && VideoModel.IsTransientError("302"));
                    check("model license gate", !VideoModel.MayAutoDownload("Unknown") && !VideoModel.MayAutoDownload("Restricted")
                        && !VideoModel.MayAutoDownload("NotAllowed") && VideoModel.MayAutoDownload("UserProvided")
                        && VideoModel.CanonicalizeLicense("cc0") == "PublicDomain");
                    check("model relations", VideoModel.RelationTypes.Length == 8 && VideoModel.IsRelation("ClipOf")
                        && !VideoModel.IsConfidenceValid(1.2));
                    check("schema v2 migrated", store.SchemaVersion() == 2 && store.Integrity() == "ok");
                    check("license roundtrip", store.SetLicense(rec.Id, "cc0") == "PublicDomain"
                        && store.Load(rec.Id).LicenseStatus == "PublicDomain" && store.SetLicense(rec.Id, "Unknown") == "Unknown");
                    check("favorite roundtrip", store.SetFavorite(rec.Id, true) && store.IsFavorite(rec.Id)
                        && store.SetFavorite(rec.Id, false) && !store.IsFavorite(rec.Id));
                    store.SetConfig("k1", "v1");
                    check("config roundtrip", store.GetConfig("k1") == "v1");
                    var rel = store.AddRelation(new VideoRelationRec { VideoId = rec.Id, RelatedVideoId = pct.Id, RelationType = "RelatedContent", Confidence = 0.8, Source = "selftest" });
                    check("relation roundtrip", rel != null && store.Relations(rec.Id).Count == 1
                        && store.AddRelation(new VideoRelationRec { VideoId = rec.Id, RelatedVideoId = pct.Id, RelationType = "Bad", Confidence = 0.5 }) == null);
                    var bk = store.BackupNow("selftest");
                    check("backup created", !string.IsNullOrEmpty(bk) && File.Exists(bk));
                    store.AddAsset(new VideoAssetRec { VideoId = rec.Id, AssetType = "Thumbnail", OriginalUrl = "https://example.com/d1.jpg", SHA256 = "deadbeef" });
                    store.AddAsset(new VideoAssetRec { VideoId = pct.Id, AssetType = "Thumbnail", OriginalUrl = "https://example.com/d2.jpg", SHA256 = "deadbeef" });
                    check("duplicate asset detected", store.DuplicateAssets().Count == 1);
                    if (Storage.FtsReady)
                    {
                        store.FtsSyncRecord("fts-probe", "中文内容测试标题", "", "", "");
                        var fts = store.FtsQuery("中文内容");
                        check("fts chinese search", fts.Count == 1 && fts[0] == "fts-probe");
                    }
                }
                // 内置知名案例数据完整性（不触网）：id 唯一、标题/摘要非空、链接均为 http(s) 绝对地址
                var cases = NotableCase.All();
                var okCases = cases.Count >= 3;
                var caseIds = new HashSet<string>();
                foreach (var nc in cases)
                {
                    caseIds.Add(nc.Id);
                    if (string.IsNullOrEmpty(nc.Id) || string.IsNullOrEmpty(nc.Title) || string.IsNullOrEmpty(nc.Summary) || nc.Links.Count == 0)
                        okCases = false;
                    else
                        foreach (var l in nc.Links)
                            if (l == null || l.Length < 2 || string.IsNullOrEmpty(l[1]) || l[1].IndexOf("http", StringComparison.OrdinalIgnoreCase) != 0)
                                okCases = false;
                }
                check("notable cases valid", okCases && caseIds.Count == cases.Count && NotableCase.Find(cases[0].Id) != null);
                // yt-dlp 定位安全（缺失时返回 null，不抛异常）
                var ytdlp = YtDlp.Resolve();
                check("ytdlp resolve safe", ytdlp == null || File.Exists(ytdlp));
                // BV→AV 转换（BiliPlus 探测的前置）：已知对实测验证
                check("bv2av known pair", VideoMeta.Bv2Av("BV1xx411c7m9") == 7);
                check("bv2av another pair", VideoMeta.Bv2Av("BV1GJ411x7h7") == 80433022);
                check("bv2av invalid rejected", VideoMeta.Bv2Av("BV0000000000") == -1 && VideoMeta.Bv2Av("av123") == -1);
                check("parse cctv vide", VideoLinks.TryParse("https://tv.cctv.com/2022/09/23/VIDEz8EmdDvdClRNjbo5Eb7O220923.shtml", out p, out v, out c) && p == "cctv" && v == "VIDEz8EmdDvdClRNjbo5Eb7O220923");
                check("parse cctv v-subdomain", VideoLinks.TryParse("https://v.cctv.com/2023/01/01/VIDEabcd1234EFGH5678.shtml", out p, out v, out c) && p == "cctv" && v == "VIDEabcd1234EFGH5678");
                check("cctv page cap", CctvMaxPage == 30);
                check("cctv catalog dimensions", CctvCatalog.Channels.Length == 17 && CctvCatalog.Categories.Length == 16);
                int colFound;
                var cols = CctvCatalog.Parse("{\"response\":{\"numFound\":350,\"docs\":[{\"column_name\":\"新闻联播\",\"channel_name\":\"CCTV-1 综合\",\"lastVIDE\":{\"videoUrl\":\"https://tv.cctv.com/2026/12/31/VIDE1.shtml\"}}]}}", out colFound);
                check("cctv catalog parse", colFound == 350 && cols.Count == 1 && cols[0]["name"].ToString() == "新闻联播" && cols[0]["lastVideoUrl"].ToString().EndsWith("VIDE1.shtml"));
                // Day2 架构基线：Provider 注册表（/api/video/providers 的唯一事实来源）
                check("provider registry lookup", ProviderRegistry.All.Count == 3
                    && ProviderRegistry.Find("internetarchive") != null && ProviderRegistry.Find("cctv") != null
                    && ProviderRegistry.Find("linkimport") != null && ProviderRegistry.Find("nope") == null);
                var pj = ProviderRegistry.ToJsonList();
                check("provider json shape", pj.Count == 3 && pj[0].Count == 3
                    && pj[0]["id"].ToString() == "internetarchive" && pj[1]["id"].ToString() == "cctv" && pj[2]["id"].ToString() == "linkimport"
                    && ((Dictionary<string, object>)pj[0]["capabilities"]).Count == 8);
                check("provider capabilities preserved", ProviderRegistry.Find("internetarchive").Capabilities.PublicSearch
                    && ProviderRegistry.Find("internetarchive").Capabilities.MediaAcquisition
                    && !ProviderRegistry.Find("cctv").Capabilities.MediaAcquisition
                    && ProviderRegistry.Find("linkimport").Kind == "link");
                // Day5  Provider 标准能力声明 + 统一结果 + 模拟 Provider
                var pd = ProviderRegistry.ToDetailJsonList();
                check("provider detail declarations", pd.Count == 3
                    && pd[0]["authMode"].ToString() == "OfficialApi"
                    && pd[1]["authMode"].ToString() == "PublicWebIndex"
                    && pd[2]["authMode"].ToString() == "UserImport"
                    && pd[2]["supports"].ToString().IndexOf("PublicWebIndex") < 0
                    && pd[0].ContainsKey("quota") && pd[0].ContainsKey("runtimeStatus"));
                var mock = new MockVideoProvider();
                var ms = mock.Search("测试", 1, 2, CancellationToken.None);
                check("mock provider tagged", ms.Ok && ms.IsTestData && ms.Total == 3 && ms.Items.Count == 3
                    && ms.Page == 1 && ms.PageSize == 2 && ms.Items[0].Title.StartsWith(MockVideoProvider.Tag));
                var ma = mock.Acquire("TEST-VIDEO-000", "https://example.invalid/test/TEST-VIDEO-000", CancellationToken.None);
                check("mock provider license gate", !ma.Ok && ma.ErrorCode == "license_required" && ma.IsTestData);
                var cts = new CancellationTokenSource(); cts.Cancel();
                check("mock provider cancel", mock.Search("x", 1, 10, cts.Token).Cancelled);
                check("lostmedia slug guard", LostMediaWiki.ValidSlug("guang-gao-de-xiao-qu") && LostMediaWiki.ValidSlug("deleted:rahomevision") && !LostMediaWiki.ValidSlug("../etc/passwd") && !LostMediaWiki.ValidSlug("a:b:c"));
                string lmSt, lmEra, lmBr;
                LostMediaWiki.ParseTitleMeta("“广告の小曲”（来源不明的出现在视频广告中的背景音乐；2013-2022年）", out lmSt, out lmEra, out lmBr);
                check("lostmedia title meta", lmSt == "来源不明" && lmEra.Contains("2013"));
                check("lostmedia link group", LostMediaWiki.LinkGroup("https://www.bilibili.com/video/av7") == "bilibili"
                    && LostMediaWiki.LinkGroup("https://archive.org/details/foo") == "archive");
                check("lostmedia cache key", LostMediaWiki.CacheKey("https://x/a").Length == 24
                    && LostMediaWiki.CacheKey("https://x/a") == LostMediaWiki.CacheKey("https://x/a")
                    && LostMediaWiki.CacheKey("https://x/a") != LostMediaWiki.CacheKey("https://x/b"));
                var cross = LostMediaWiki.CrossCheck(new List<string> { "https://www.bilibili.com/video/av7" }, store);
                check("lostmedia crosscheck", cross.Count == 1 && cross[0]["platform"].ToString() == "bilibili" && !((bool)cross[0]["inLibrary"]));
            }
            catch (Exception ex)
            {
                lines.Add("ERROR " + ex.GetType().Name + ": " + ex.Message);
                fails++;
            }
            // 断言数按 PASS/FAIL 行计，不依赖与 summary 的相对位置
            var checks = lines.Count(l => l.StartsWith("PASS ", StringComparison.Ordinal) || l.StartsWith("FAIL ", StringComparison.Ordinal));
            var summary = fails == 0 ? ("SELFTEST OK (" + checks + " checks)") : ("SELFTEST FAILED (" + fails + " failures / " + checks + " checks)");
            lines.Add(summary);
            var summaryFile = Path.Combine(dir, "selftest.txt");
            try { File.WriteAllText(summaryFile, string.Join(Environment.NewLine, lines), Encoding.UTF8); } catch { }
            foreach (var l in lines) { try { Console.WriteLine(l); } catch { } }
            try { Console.WriteLine("result file: " + summaryFile); } catch { }
            return fails == 0 ? 0 : 1;
        }
    }
}
