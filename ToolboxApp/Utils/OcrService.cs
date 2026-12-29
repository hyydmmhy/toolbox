using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ToolboxApp.Utils
{
    internal static class OcrService
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static readonly CancellationTokenSource ShutdownCancellation = new CancellationTokenSource();
        private static PpOcrEngine _engine;

        // 调用方保留位图所有权，等待识别任务结束后再释放。
        internal static Task<string> RecognizeAsync(Bitmap bitmap, Action<string, int> onProgress,
            CancellationToken token)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));

            return Task.Run(async () =>
            {
                using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    token, ShutdownCancellation.Token))
                {
                    var cancellationToken = cancellation.Token;
                    await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await OcrModelManager.EnsureModelsAsync(onProgress, cancellationToken).ConfigureAwait(false);
                        cancellationToken.ThrowIfCancellationRequested();
                        onProgress?.Invoke("正在识别…", -1);
                        _engine ??= new PpOcrEngine();
                        cancellationToken.ThrowIfCancellationRequested();
                        var lines = _engine.Recognize(bitmap);
                        cancellationToken.ThrowIfCancellationRequested();
                        return string.Join(Environment.NewLine, lines.Select(line => line.Text));
                    }
                    finally { Gate.Release(); }
                }
            }, token);
        }

        internal static Task ClearCacheAsync()
        {
            return Task.Run(async () =>
            {
                await Gate.WaitAsync(ShutdownCancellation.Token).ConfigureAwait(false);
                try
                {
                    ShutdownCancellation.Token.ThrowIfCancellationRequested();
                    var engine = _engine;
                    _engine = null;
                    engine?.Dispose();
                    OcrModelManager.ClearCache();
                    if (Directory.Exists(OcrModelManager.ModelDirectory))
                        throw new IOException("模型缓存未能完全清除，请稍后重试");
                }
                finally { Gate.Release(); }
            });
        }

        internal static Task ShutdownAsync()
        {
            return Task.Run(async () =>
            {
                ShutdownCancellation.Cancel();
                await Gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var engine = _engine;
                    _engine = null;
                    engine?.Dispose();
                }
                finally { Gate.Release(); }
            });
        }
    }
}
