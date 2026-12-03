using System;
using System.Collections.Concurrent;

namespace HIOps.EndpointSensor.Core
{
    /// <summary>
    /// 终端指纹滑动限流器 (Tier 1 告警治理)
    /// 在 5 分钟滑动窗口内对相同异常指纹实施本地压制，彻底杜绝单机刷屏风暴 (如 XXK007 4800+ 刷屏)
    /// </summary>
    public class FingerprintThrottler
    {
        private static readonly Lazy<FingerprintThrottler> _instance = 
            new Lazy<FingerprintThrottler>(() => new FingerprintThrottler());

        public static FingerprintThrottler Instance
        {
            get { return _instance.Value; }
        }

        private class ThrottleEntry
        {
            public DateTime FirstSeenUtc { get; set; }
            public DateTime LastReportedUtc { get; set; }
            public int HitCount { get; set; }
        }

        private readonly ConcurrentDictionary<string, ThrottleEntry> _cache = 
            new ConcurrentDictionary<string, ThrottleEntry>(StringComparer.OrdinalIgnoreCase);

        private readonly TimeSpan _window = TimeSpan.FromMinutes(5);

        /// <summary>
        /// 判定当前指纹是否应当上报
        /// </summary>
        /// <param name="fingerprint">异常指纹哈希</param>
        /// <param name="currentHitCount">当前累计命中次数</param>
        /// <returns>true: 应当上报 (首次发生或窗口期满汇总); false: 应当在端侧抑制</returns>
        public bool ShouldDispatch(string fingerprint, out int currentHitCount)
        {
            if (string.IsNullOrEmpty(fingerprint))
            {
                currentHitCount = 1;
                return true;
            }

            var now = DateTime.UtcNow;
            var entry = _cache.AddOrUpdate(
                fingerprint,
                k => new ThrottleEntry { FirstSeenUtc = now, LastReportedUtc = now, HitCount = 1 },
                (k, old) =>
                {
                    if (now - old.FirstSeenUtc > _window)
                    {
                        // 窗口已过期，重置窗口并允许上报增量汇总
                        return new ThrottleEntry { FirstSeenUtc = now, LastReportedUtc = now, HitCount = 1 };
                    }
                    old.HitCount++;
                    return old;
                }
            );

            currentHitCount = entry.HitCount;
            // 首次命中时上报；窗口期内重复命中则在端侧抑制，杜绝刷屏
            return entry.HitCount == 1;
        }

        public void Reset()
        {
            _cache.Clear();
        }
    }
}
