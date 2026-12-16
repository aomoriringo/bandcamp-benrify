using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Windows.Threading;
using BandcampBenrify.Core.Sync;
using BandcampBenrify.Infrastructure;
using BandcampBenrify.ViewModels;

namespace BandcampBenrify.Services;

/// <summary>
/// iPhone との同期の受け口の開け閉め。「iPhone と同期」を始めるまで、受け口は開かず、ファイルも作らない。
/// すべて画面のスレッドで呼ぶこと。
/// </summary>
public sealed class PhoneSyncService(MainViewModel vm, DataFolderUse folder) : IDisposable
{
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private SyncPairing? _pairing;
    private SyncHost? _host;
    private SyncServer? _server;

    /// <summary>組、受け口、同期の結果のどれかが変わった。</summary>
    public event Action? Changed;

    /// <summary>「iPhone と同期」を始めているか (受け口を開けなかったときも含む)。</summary>
    public bool IsEnabled => _pairing is { IsEnabled: true };

    /// <summary>受け口を開いていて、iPhone からつなげる。</summary>
    public bool IsOpen => _server is not null;

    public bool HasPhone => _pairing is { HasPhone: true };

    public DateTimeOffset? LastSyncAt => HasPhone ? _pairing!.LastSyncAt : null;

    public IReadOnlyList<SyncResult> LastResults => HasPhone ? _pairing!.LastResults : [];

    /// <summary>いま同期できない理由。無ければ null。</summary>
    public string? Error { get; private set; }

    /// <summary>前に「iPhone と同期」を始めているか。画面を作る前に調べる。読めないときは、始めているかもしれないので true。</summary>
    public static bool WasStarted()
    {
        try
        {
            using var pairing = File.Exists(AppPaths.SyncFile) ? SyncPairing.Load(AppPaths.SyncFile, new UserProtector()) : null;
            return pairing is { IsEnabled: true };
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            return true;
        }
    }

    /// <summary>起動したとき: 前に始めていれば受け口を開く。使っていない人には何もしない。</summary>
    public void Restore()
    {
        if (File.Exists(AppPaths.SyncFile) && LoadPairing() && _pairing!.IsEnabled)
        {
            Open();
        }

        if (Error is not null)
        {
            vm.StatusText = Error;
        }

        Changed?.Invoke();
    }

    /// <summary>始める。受け口を開けなかったときに、もう一度試すのにも使う。</summary>
    public void Start()
    {
        if (IsOpen)
        {
            return;
        }

        if (folder.HasOthers())
        {
            Error = "Benrify が 2 つ以上開いています。ほかの Benrify を閉じてから、もう一度押してください";
        }
        else if (LoadPairing())
        {
            try
            {
                _pairing!.Enable();
                Open();
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                Error = "同期の記録を保存できませんでした: " + ex.Message;
            }
        }

        Changed?.Invoke();
    }

    /// <summary>組を解除して受け口を閉じる。前の iPhone はつながらなくなる。</summary>
    public void Unpair()
    {
        try
        {
            _pairing?.Unpair();
            Close();
            Error = null;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            Error = "連携を解除できませんでした: " + ex.Message;
        }

        Changed?.Invoke();
    }

    /// <summary>QR に入れるリンク。つなぐ先は変わることがあるので、出すたびに調べ直す。受け口が閉じていれば null。</summary>
    public string? CreateLink() =>
        _server is { } server ? _pairing!.CreateLink(Environment.MachineName, SyncNetwork.LocalHosts(), server.Port).ToUri() : null;

    /// <summary>「チェック 12、移動 3 (見送り 1)」。操作が無ければ空。</summary>
    public static string Summary(IReadOnlyCollection<SyncResult> results)
    {
        var skipped = results.Count(r => r.IsSkipped);
        var moves = results.Count(r => !r.IsSkipped && r.Kind == SyncKind.Move);
        var checks = results.Count - skipped - moves;
        var applied = string.Join("、", new[] { checks > 0 ? $"チェック {checks}" : "", moves > 0 ? $"移動 {moves}" : "" }.Where(s => s.Length > 0));
        return string.Join(' ', new[] { applied, skipped > 0 ? $"(見送り {skipped})" : "" }.Where(s => s.Length > 0));
    }

    public static string SkipReason(SyncResult result) => result.Outcome switch
    {
        SyncOutcome.SourceQueueMissing => "元のキューが消されていました",
        SyncOutcome.TargetQueueMissing => "移動先のキューが消されていました",
        _ => "曲がキューから消されていました",
    };

    public void Dispose()
    {
        Close();
        _pairing?.Dispose();
    }

    private bool LoadPairing()
    {
        Error = null;
        _pairing?.Dispose();
        _pairing = null;
        try
        {
            _pairing = SyncPairing.Load(AppPaths.SyncFile, new UserProtector());
            return true;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            // 組にし直すと iPhone の未送信の操作が行き先を失うので、読めるまで待つ
            Error = "iPhone との同期の記録を読めませんでした。Benrify を開き直してください: " + ex.Message;
            return false;
        }
    }

    private void Open()
    {
        var pairing = _pairing!;
        var host = new SyncHost(pairing, vm.SyncDesk, TimeProvider.System);
        var server = new SyncServer(pairing, host, Environment.MachineName, action => _ui.InvokeAsync(action).Task, address: Address);
        server.Synced += OnSynced;
        server.Failed += ex => Debug.WriteLine(ex);
        try
        {
            server.Start();
        }
        catch (SocketException ex)
        {
            Debug.WriteLine(ex);
            Error = "同期の受け口を開けませんでした。ほかの Benrify が開いていないか確かめてください";
            return;
        }

        (_server, _host) = (server, host);
    }

    /// <summary>
    /// 受け口を開く番地。開発用の版だけ、環境変数 BENRIFY_SYNC_LOOPBACK があればこの PC の中からしかつながらないようにする
    /// (試すたびにファイアウォールの確認を出さないため)。
    /// </summary>
    private static IPAddress Address =>
#if DEBUG
        Environment.GetEnvironmentVariable("BENRIFY_SYNC_LOOPBACK") is { Length: > 0 } ? IPAddress.Loopback :
#endif
        IPAddress.Any;

    private void Close()
    {
        if (_server is not { } server)
        {
            return;
        }

        // 受け口の側は画面のスレッドを待たずに終わるので、ここで待っても固まらない
        (_server, _host) = (null, null);
        server.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
    }

    private void OnSynced(SyncResponse response)
    {
        if (response.Refusal is null)
        {
            vm.StatusText = "iPhone と同期しました" + (Summary(response.Results) is { Length: > 0 } summary ? ": " + summary : "");
        }
        else if (RefusalText(response.Refusal.Value) is { } reason)
        {
            vm.StatusText = "iPhone と同期できませんでした: " + reason;
        }

        Changed?.Invoke();
    }

    private string? RefusalText(SyncRefusal refusal) => refusal switch
    {
        SyncRefusal.SaveFailed => "保存に失敗しました" + (_host?.LastError is { } ex ? $" ({ex.Message})" : ""),
        SyncRefusal.DataUnavailable => "起動したときにキューかチェックを読み込めていません。Benrify を開き直してください",
        SyncRefusal.Busy => "キューの削除を確認しているところです。確認を閉じてから、iPhone でもう一度同期してください",
        _ => null,
    };

    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException or CryptographicException;

    /// <summary>合言葉と秘密鍵を、この PC のこのユーザーだけが読める形にする (DPAPI)。</summary>
    private sealed class UserProtector : ISecretProtector
    {
        public byte[] Protect(byte[] data) => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);

        public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
    }
}