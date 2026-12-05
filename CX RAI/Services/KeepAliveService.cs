using System;
using System.Threading.Tasks;
using System.Threading;
using Windows.ApplicationModel.ExtendedExecution;

namespace CX_RAI.Services
{
    /// <summary>
    /// 后台保活：系统划词、桌面宠物、托盘退出联动都依赖 UWP 应用在后台持续处理桥接文件。
    /// Win11 对后台 UWP 应用的挂起更激进（后台片刻即挂起/休眠），挂起后所有桥接管道冻结：
    ///   • 划词请求无人处理 → 结果窗一直"正在生成"直到超时、解释窗口无结果
    ///   • 托盘退出的 shutdown 请求不送达 → UWP 不随托盘退出关闭
    ///   • 宠物点击请求不执行
    /// 通过 ExtendedExecutionSession（Unspecified）保持应用在后台存活；
    /// 被系统吊销后自动重新申请（30 秒节流，防止反复申请被拒）。
    /// </summary>
    public static class KeepAliveService
    {
        private static ExtendedExecutionSession _session;
        private static DateTime _lastRevokedUtc = DateTime.MinValue;
        private static readonly SemaphoreSlim _sessionLock = new SemaphoreSlim(1, 1);
        private static readonly object _stateLock = new object();
        private static volatile bool _stopped;

        public static void Stop()
        {
            ExtendedExecutionSession session;
            lock (_stateLock)
            {
                _stopped = true;
                session = _session;
                _session = null;
            }
            session?.Dispose();
        }

        /// <summary>应用启动/恢复时调用：申请后台保活（桌面端）。</summary>
        public static void Start()
        {
            if (_stopped) return;
            _ = EnsureSessionAsync();
        }

        public static async Task<bool> EnsureActiveAsync()
        {
            await EnsureSessionAsync();
            return !_stopped && _session != null;
        }

        private static async Task EnsureSessionAsync()
        {
            await _sessionLock.WaitAsync();
            ExtendedExecutionSession acquiring = null;
            try
            {
                if (_stopped || _session != null) return;
                if (DateTime.UtcNow - _lastRevokedUtc < TimeSpan.FromSeconds(30)) return;
                var session = new ExtendedExecutionSession
                {
                    Reason = ExtendedExecutionReason.Unspecified,
                    Description = "系统划词与桌面宠物后台服务"
                };
                acquiring = session;
                int revoked = 0;
                session.Revoked += (s, e) =>
                {
                    Interlocked.Exchange(ref revoked, 1);
                    lock (_stateLock)
                    {
                        _lastRevokedUtc = DateTime.UtcNow;
                        if (ReferenceEquals(_session, session)) _session = null;
                    }
                    try { session.Dispose(); } catch { }
                    _ = Task.Run(async () =>
                    {
                        try { await Task.Delay(TimeSpan.FromSeconds(30)); await EnsureSessionAsync(); }
                        catch { }
                    });
                };
                ExtendedExecutionResult result = await session.RequestExtensionAsync();
                if (_stopped || result == ExtendedExecutionResult.Denied) return;
                lock (_stateLock)
                {
                    // Stop/revocation may race the async permission request. Neither
                    // may reinstall a disposed extension after explicit application exit.
                    if (_stopped || Volatile.Read(ref revoked) != 0) return;
                    _session = session;
                    acquiring = null;
                }
            }
            catch { }
            finally
            {
                try { acquiring?.Dispose(); } catch { }
                _sessionLock.Release();
            }
        }
    }
}
