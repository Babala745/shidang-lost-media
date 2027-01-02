// Day 5: Provider plugin contracts, unified result envelope and a clearly-labeled mock provider.
// C# 7.3 / zero dependencies. Mock data is never wired into live search or the video library.
using System;
using System.Collections.Generic;
using System.Threading;

namespace ShiDang
{
    internal sealed class UnifiedResult<T>
    {
        public bool Ok;
        public string ProviderId = "";
        public T Data;
        public List<T> Items = new List<T>();
        public int Page = 1;
        public int PageSize = 20;
        public int Total;
        public string Sort = "relevance";
        public string Error = "";
        public string ErrorCode = "";
        public bool Retryable = false;
        public bool Timeout = false;
        public bool RateLimited = false;
        public bool Cancelled;
        public int RetryAfterSeconds = 0;
        public long DurationMs = 0;
        public bool IsTestData = false;
    }

    internal sealed class UnifiedVideoItem
    {
        public string Platform = "";
        public string PlatformVideoId = "";
        public string Title = "";
        public string Description = "";
        public string CreatorName = "";
        public string CreatorId = "";
        public string PublishedAt = "";
        public int DurationSeconds = 0;
        public string OriginalUrl = "";
        public string CanonicalUrl = "";
        public string ThumbnailUrl = "";
        public string LicenseStatus = "Unknown";
        public string Tags = "";
        public bool IsTestData = false;
    }

    internal sealed class UnifiedAvailability
    {
        public string Status = "Unknown";
        public string ErrorCode = "";
        public string Method = "";
        public bool IsTestData = false;
    }

    internal sealed class UnifiedAcquisitionResult
    {
        public string FilePath = "";
        public string Sha256 = "";
        public long FileSize = 0;
        public string LicenseStatus = "Unknown";
        public bool IsTestData = false;
    }

    // 统一接口：分页 / 排序 / 超时 / 限流 / 错误 / 重试 / 取消 / 去重 由 UnifiedResult 承载
    internal interface IVideoSearchProvider
    {
        string Id { get; }
        UnifiedResult<UnifiedVideoItem> Search(string query, int page, int pageSize, CancellationToken ct);
    }

    internal interface IVideoMetadataProvider
    {
        string Id { get; }
        UnifiedResult<UnifiedVideoItem> GetMetadata(string platformVideoId, string canonicalUrl, CancellationToken ct);
    }

    internal interface IVideoAvailabilityProvider
    {
        string Id { get; }
        UnifiedResult<UnifiedAvailability> Probe(string platformVideoId, string canonicalUrl, CancellationToken ct);
    }

    internal interface IVideoAcquisitionProvider
    {
        string Id { get; }
        UnifiedResult<UnifiedAcquisitionResult> Acquire(string platformVideoId, string canonicalUrl, CancellationToken ct);
    }

    // 后续平台域预留契约：接口存在即定义边界，不伪造已接入的实现
    internal interface IArchiveProvider { string Id { get; } bool SupportsHistoricalSnapshot { get; } }
    internal interface IImageSearchProvider { string Id { get; } bool SupportsPublicSearch { get; } }
    internal interface IAudioSearchProvider { string Id { get; } bool SupportsPublicSearch { get; } }
    internal interface IWebsiteArchiveProvider { string Id { get; } bool SupportsSnapshot { get; } }

    // 仅用于测试统一接口的模拟 Provider；所有输出强制带 [TEST-DATA] 与 IsTestData=true
    internal sealed class MockVideoProvider : IVideoSearchProvider, IVideoMetadataProvider,
        IVideoAvailabilityProvider, IVideoAcquisitionProvider
    {
        public string Id { get { return "mock-test"; } }
        public const string Tag = "[TEST-DATA]";

        static UnifiedResult<T> Base<T>()
        {
            return new UnifiedResult<T> { ProviderId = "mock-test", IsTestData = true, Ok = true };
        }

        public UnifiedResult<UnifiedVideoItem> Search(string query, int page, int pageSize, CancellationToken ct)
        {
            var r = Base<UnifiedVideoItem>();
            if (ct.IsCancellationRequested) { r.Cancelled = true; r.Ok = false; return r; }
            page = Math.Max(1, page);
            pageSize = Math.Max(1, Math.Min(50, pageSize));
            r.Page = page; r.PageSize = pageSize;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < 3; i++)
            {
                var id = "TEST-VIDEO-" + i.ToString("D3");
                if (!seen.Add(id)) continue; // 去重
                r.Items.Add(new UnifiedVideoItem
                {
                    Platform = "mock-test", PlatformVideoId = id,
                    Title = Tag + " Mock Video " + i + " (" + (query ?? "") + ")",
                    CanonicalUrl = "https://example.invalid/test/" + id,
                    OriginalUrl = "https://example.invalid/test/" + id,
                    LicenseStatus = "Unknown", IsTestData = true
                });
            }
            r.Total = 3;
            return r;
        }

        public UnifiedResult<UnifiedVideoItem> GetMetadata(string platformVideoId, string canonicalUrl, CancellationToken ct)
        {
            var r = Base<UnifiedVideoItem>();
            if (ct.IsCancellationRequested) { r.Cancelled = true; r.Ok = false; return r; }
            r.Data = new UnifiedVideoItem
            {
                Platform = "mock-test", PlatformVideoId = platformVideoId ?? "TEST-VIDEO-000",
                Title = Tag + " Mock Metadata", CanonicalUrl = canonicalUrl ?? "https://example.invalid/test/TEST-VIDEO-000",
                OriginalUrl = canonicalUrl ?? "https://example.invalid/test/TEST-VIDEO-000",
                LicenseStatus = "Unknown", IsTestData = true
            };
            return r;
        }

        public UnifiedResult<UnifiedAvailability> Probe(string platformVideoId, string canonicalUrl, CancellationToken ct)
        {
            var r = Base<UnifiedAvailability>();
            if (ct.IsCancellationRequested) { r.Cancelled = true; r.Ok = false; return r; }
            r.Data = new UnifiedAvailability { Status = "Unknown", Method = "mock-test", IsTestData = true };
            return r;
        }

        public UnifiedResult<UnifiedAcquisitionResult> Acquire(string platformVideoId, string canonicalUrl, CancellationToken ct)
        {
            // 许可Unknown -> 拒绝获取，与主程序的许可闸门一致
            var r = Base<UnifiedAcquisitionResult>();
            r.Ok = false; r.Error = "许可状态 Unknown：拒绝自动获取测试数据媒体"; r.ErrorCode = "license_required";
            return r;
        }
    }
}
