// Day 3: unified video data model (enums as canonical string sets, validation and policy helpers).
// C# 7.3 / zero third-party dependencies. All legacy records remain valid because values are additive.
using System;
using System.Collections.Generic;

namespace ShiDang
{
    internal static class VideoModel
    {
        public const string ModelVersion = "2.0";

        // 9 availability states. Network timeout / rate limit / platform outage must never map to Deleted.
        public static readonly string[] AvailabilityStatuses =
        {
            "Available", "Private", "Deleted", "RegionBlocked", "LoginRequired",
            "AgeRestricted", "CopyrightBlocked", "TemporarilyUnavailable", "Unknown"
        };

        public static readonly string[] AssetKinds =
        {
            "OriginalVideo", "Audio", "Subtitle", "Transcript", "Thumbnail",
            "WebSnapshot", "Screenshot", "Metadata"
        };

        // Legacy AssetType names kept as aliases so existing DB rows are readable.
        public static readonly string[] LegacyAssetKinds =
        {
            "Video", "Thumbnail", "Snapshot", "PageSnapshot", "Media", "Audio", "Subtitle"
        };

        public static readonly string[] EvidenceTypes =
        {
            "page_url", "api_probe", "status_check", "wayback_snapshot", "web_archive",
            "screenshot", "hash", "user_note", "import", "cctv_page", "biliplus"
        };

        public static readonly string[] RelationTypes =
        {
            "SameVideo", "Reupload", "Mirror", "EditedVersion", "ClipOf",
            "Compilation", "RelatedContent", "Unknown"
        };

        // 7 license states. Only explicit permission allows automatic media acquisition.
        public static readonly string[] LicenseStatuses =
        {
            "Allowed", "UserProvided", "ExplicitlyLicensed", "PublicDomain",
            "Restricted", "Unknown", "NotAllowed"
        };

        public static bool IsAvailability(string s) { return Contains(AvailabilityStatuses, s); }
        public static bool IsAssetKind(string s) { return Contains(AssetKinds, s) || Contains(LegacyAssetKinds, s); }
        public static bool IsEvidenceType(string s) { return Contains(EvidenceTypes, s); }
        public static bool IsRelation(string s) { return Contains(RelationTypes, s); }
        public static bool IsLicense(string s) { return Contains(LicenseStatuses, s); }

        static bool Contains(string[] set, string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < set.Length; i++)
                if (set[i].Equals(s, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // Transient / unknown transport failures must never be reported as Deleted.
        public static bool IsTransientError(string code)
        {
            var c = (code ?? "").Trim();
            if (c.Length == 0) return false;
            if (c == "ERR" || c == "timeout" || c == "network" || c == "rate_limit" || c == "302")
                return true;
            int n;
            if (int.TryParse(c, out n) && (n == 302 || n == 408 || n == 429 || (n >= 500 && n <= 599)))
                return true;
            return c.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0
                || c.IndexOf("temporarily", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string NormalizeAvailability(string status, string errorCode)
        {
            if (!IsAvailability(status)) return "Unknown";
            if (IsTransientError(errorCode) && status == "Deleted") return "Unknown";
            for (int i = 0; i < AvailabilityStatuses.Length; i++)
                if (AvailabilityStatuses[i].Equals(status, StringComparison.OrdinalIgnoreCase))
                    return AvailabilityStatuses[i];
            return "Unknown";
        }

        // Canonicalize free-form license text from user/import into the 7-state set.
        public static string CanonicalizeLicense(string raw)
        {
            var s = (raw ?? "").Trim();
            if (s.Length == 0) return "Unknown";
            if (IsLicense(s))
            {
                for (int i = 0; i < LicenseStatuses.Length; i++)
                    if (LicenseStatuses[i].Equals(s, StringComparison.OrdinalIgnoreCase))
                        return LicenseStatuses[i];
            }
            if (s.Equals("cc0", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("pd", StringComparison.OrdinalIgnoreCase) ||
                s.IndexOf("public domain", StringComparison.OrdinalIgnoreCase) >= 0) return "PublicDomain";
            if (s.IndexOf("cc by", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.Equals("creative_commons", StringComparison.OrdinalIgnoreCase)) return "ExplicitlyLicensed";
            if (s.IndexOf("user", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("own", StringComparison.OrdinalIgnoreCase) >= 0) return "UserProvided";
            if (s.Equals("deny", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("no", StringComparison.OrdinalIgnoreCase)) return "NotAllowed";
            return "Unknown";
        }

        // Day 3 hard rule: never auto-download media when license is unclear or denied.
        public static bool MayAutoDownload(string license)
        {
            var l = CanonicalizeLicense(license);
            return l == "Allowed" || l == "UserProvided" || l == "ExplicitlyLicensed" || l == "PublicDomain";
        }

        public static bool IsConfidenceValid(double c) { return c >= 0.0 && c <= 1.0; }
    }

    internal sealed class VideoRelationRec
    {
        public string Id = "";
        public string VideoId = "";
        public string RelatedVideoId = "";
        public string RelationType = "Unknown";
        public double Confidence;
        public string Source = "";
        public bool ConfirmedByUser;
        public string Notes = "";
        public string CreatedAt = "";
        public string UpdatedAt = "";
    }
}
