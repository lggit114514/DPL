using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DPL.Services.Multiplayer;

/// <summary>联机阶段。</summary>
public enum TerracottaPhase
{
    /// <summary>未启动。</summary>
    Idle,

    /// <summary>正在启动联机核心。</summary>
    Starting,

    /// <summary>核心已启动，等待下一步操作。</summary>
    Waiting,

    /// <summary>房主正在扫描 Minecraft 局域网世界。</summary>
    HostScanning,

    /// <summary>房主正在建立房间。</summary>
    HostStarting,

    /// <summary>房间已建立。</summary>
    HostReady,

    /// <summary>加入方正在连接房主。</summary>
    GuestConnecting,

    /// <summary>加入方正在建立 P2P 连接。</summary>
    GuestStarting,

    /// <summary>加入成功。</summary>
    GuestReady,

    /// <summary>发生错误。</summary>
    Failed,
}

/// <summary>Terracotta 当前状态快照。</summary>
public sealed record TerracottaStatus(
    TerracottaPhase Phase,
    string Message,
    string? RoomCode = null,
    string? ServerAddress = null,
    bool FriendJoined = false,
    int? ExceptionType = null,
    string? Detail = null);

/// <summary>联机核心相关异常。</summary>
public class TerracottaException : Exception
{
    /// <summary>创建异常。</summary>
    public TerracottaException(string message, Exception? innerException = null, string? detail = null)
        : base(message, innerException)
    {
        Detail = detail;
    }

    /// <summary>可展示给用户的补充信息（进程输出 / API 响应等）。</summary>
    public string? Detail { get; }
}

/// <summary>联机核心二进制不存在或无法部署。</summary>
public sealed class TerracottaBinaryMissingException : TerracottaException
{
    /// <summary>创建异常。</summary>
    public TerracottaBinaryMissingException(string message, string? detail = null)
        : base(message, null, detail)
    {
    }
}

/// <summary>
/// Terracotta 进程与 HTTP API 管理器。
///
/// Terracotta 本身是一个独立 Rust 程序，DPL 不重写 P2P / EasyTier 逻辑：
/// 1. 使用 <c>--hmcl &lt;port-file&gt;</c> 启动未经修改的二进制；
/// 2. 从 port-file 读取本地 HTTP API 端口（stdout 同时保留为兜底日志）；
/// 3. 通过 <c>/state</c> 轮询房间号、成员和连接状态；
/// 4. 通过 <c>/state/scanning</c>、<c>/state/guesting</c> 创建 / 加入房间；
/// 5. 停止时先请求 <c>/panic?peaceful=true</c>，再强制结束进程树。
/// </summary>
public sealed class TerracottaProcessManager : IAsyncDisposable, IDisposable
{
    private static readonly Regex RoomCodeRegex = new(
        @"(?<code>U/[0-9A-Z]{4}(?:-[0-9A-Z]{4}){3})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Terracotta 内置的 public.easytier.top / public2.easytier.cn 在部分网络下会被 DNS 污染。
    // 通过 public_nodes 追加官方文档提供的稳定镜像节点，保留内置节点作为回退。
    private const string StablePublicNode1 = "https://etnode.zkitefly.eu.org/node1";
    private const string StablePublicNode2 = "https://etnode.zkitefly.eu.org/node2";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _statusSync = new();
    private readonly StringBuilder _processError = new();

    private Process? _process;
    private HttpClient? _http;
    private CancellationTokenSource? _pollCts;
    private Task? _pollTask;
    private string? _portFile;
    private string? _currentRoom;
    private bool _intentionalStop;
    private bool _disposed;

    private TerracottaStatus _status = new(TerracottaPhase.Idle, "未联机");

    /// <summary>状态变化（可能来自后台轮询线程，UI 层需自行切回 UI 线程）。</summary>
    public event Action<TerracottaStatus>? StatusChanged;

    /// <summary>联机核心的日志行。</summary>
    public event Action<string>? LogReceived;

    /// <summary>当前状态。</summary>
    public TerracottaStatus Status
    {
        get
        {
            lock (_statusSync)
                return _status;
        }
    }

    /// <summary>联机核心是否仍在运行。</summary>
    public bool IsRunning
    {
        get
        {
            var process = _process;
            try
            {
                return process is { HasExited: false };
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 创建房间（房主）。调用返回时核心已启动并已发出扫描请求，
    /// 房间号与后续状态由后台轮询通过 <see cref="StatusChanged"/> 推送。
    /// </summary>
    public async Task StartHostAsync(string playerName, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();

            // 不允许“新建房间”隐式杀掉正在运行的联机核心：只有用户主动停止 /
            // 关闭启动器时才可以终止进程。重复点击开始按钮时直接提示。
            if (IsRunning)
                throw new TerracottaException("联机核心已经在运行，请先点击“停止联机”再重新开始。");

            await StopCoreAsync().ConfigureAwait(false);
            await StartProcessAsync(cancellationToken).ConfigureAwait(false);

            // 先发布初始状态并启动轮询，再发送开房命令：即使 HTTP 响应/超时
            // 发生在 host-ok 之后，轮询也能继续观察真实状态，且后续状态
            // 不会被这里的初始提示覆盖，更不会因为启动异常去杀进程。
            Publish(new TerracottaStatus(
                TerracottaPhase.Waiting,
                "正在扫描 Minecraft 局域网世界，请先在游戏里对局域网开放。"));
            StartPolling();

            var query = "?";
            if (!string.IsNullOrWhiteSpace(playerName))
                query += "player=" + Uri.EscapeDataString(playerName.Trim()) + "&";
            query += PublicNodeQuery();

            try
            {
                await SendCommandAsync("state/scanning" + query, cancellationToken).ConfigureAwait(false);
            }
            catch (TerracottaException ex) when (IsRunning && ex.InnerException is TaskCanceledException)
            {
                // 核心仍活着，只是指令 HTTP 响应超时；/state 轮询会继续确认
                // 是否真的进入了 host-scanning / host-ok，绝不能在这里停进程。
                LogReceived?.Invoke("[Terracotta] 开房指令响应超时，继续通过 /state 轮询确认。");
            }
        }
        catch (OperationCanceledException)
        {
            await SafeStopCoreAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            await HandleStartFailureAsync(ex).ConfigureAwait(false);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 加入房间（房客）。房间码会自动补上 <c>U/</c> 前缀并转为大写。
    /// </summary>
    public async Task StartGuestAsync(
        string roomCode,
        string playerName,
        CancellationToken cancellationToken = default)
    {
        var normalizedRoom = NormalizeRoomCode(roomCode)
                             ?? throw new TerracottaException("房间码格式不正确，应为 U/XXXX-XXXX-XXXX-XXXX。");

        // 标准化时已按 Scaffolding 协议校验 16 位 base34、7 倍数校验位，
        // 并推导出同一 seed 对应的 network name / secret；实际 EasyTier 参数由 Terracotta 生成。

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();

            // 房客模式同样必须保持既有进程存活；重新加入前请先显式停止联机。
            if (IsRunning)
                throw new TerracottaException("联机核心已经在运行，请先点击“停止联机”再重新开始。");

            await StopCoreAsync().ConfigureAwait(false);
            await StartProcessAsync(cancellationToken).ConfigureAwait(false);

            _currentRoom = FormatRoomCode(normalizedRoom);

            // 同样先发布初始状态并启动轮询，保证扫码/握手中的状态变化不会丢失。
            Publish(new TerracottaStatus(
                TerracottaPhase.GuestConnecting,
                "正在连接房主…",
                RoomCode: _currentRoom));
            StartPolling();

            var query = "?room=" + Uri.EscapeDataString(normalizedRoom);
            if (!string.IsNullOrWhiteSpace(playerName))
                query += "&player=" + Uri.EscapeDataString(playerName.Trim());
            query += PublicNodeQuery();

            try
            {
                await SendCommandAsync("state/guesting" + query, cancellationToken).ConfigureAwait(false);
            }
            catch (TerracottaException ex) when (IsRunning && ex.InnerException is TaskCanceledException)
            {
                // 同上：加入指令超时不等于进程失败，保留进程并让轮询决定最终状态。
                LogReceived?.Invoke("[Terracotta] 加入指令响应超时，继续通过 /state 轮询确认。");
            }
        }
        catch (OperationCanceledException)
        {
            await SafeStopCoreAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            await HandleStartFailureAsync(ex).ConfigureAwait(false);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>停止联机并清空本次会话的房间 / 地址。</summary>
    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>把用户输入整理成 Terracotta 接受的标准房间码；格式错误时返回 null。</summary>
    public static string? NormalizeRoomCode(string? input)
        => TerracottaRoomCode.Normalize(input);

    /// <summary>展示用房间码（标准 <c>U/XXXX-XXXX-XXXX-XXXX</c>）。</summary>
    public static string? FormatRoomCode(string? roomCode)
        => TerracottaRoomCode.Format(roomCode);

    private async Task StartProcessAsync(CancellationToken cancellationToken)
    {
        if (!await TerracottaBinaryProvider.EnsureInstalledAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new TerracottaBinaryMissingException(
                "联机核心未找到 请点击这里头下载",
                TerracottaBinaryProvider.LastError);
        }

        _intentionalStop = false;
        _processError.Clear();
        _currentRoom = null;

        var binary = TerracottaBinaryProvider.BinaryPath;
        var runtimeDirectory = Path.Combine(TerracottaBinaryProvider.InstallDirectory, "runtime");
        Directory.CreateDirectory(runtimeDirectory);

        _portFile = Path.Combine(runtimeDirectory, $"port-{Guid.NewGuid():N}.json");
        TryDeleteFile(_portFile);

        Publish(new TerracottaStatus(TerracottaPhase.Starting, "正在启动联机核心…"));

        var startInfo = new ProcessStartInfo
        {
            FileName = binary,
            WorkingDirectory = TerracottaBinaryProvider.InstallDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // Windows 上 --hmcl 只会作为引导进程：它再拉起 --hmcl2 子进程，自己等 port-file 出现后退出。
        // 直接使用 --hmcl2 可以避免把“引导进程退出”误判为联机失败；其他平台 --hmcl 就是实际进程。
        startInfo.ArgumentList.Add(OperatingSystem.IsWindows() ? "--hmcl2" : "--hmcl");
        startInfo.ArgumentList.Add(_portFile);

        var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true,
        };
        process.OutputDataReceived += OnProcessOutput;
        process.ErrorDataReceived += OnProcessError;
        process.Exited += OnProcessExited;

        if (!process.Start())
            throw new TerracottaException("联机核心进程启动失败。");

        _process = process;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var port = await WaitForPortAsync(cancellationToken).ConfigureAwait(false);
        _http = new HttpClient
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
            Timeout = TimeSpan.FromSeconds(5),
        };

        await WaitForWaitingAsync(cancellationToken).ConfigureAwait(false);
        LogReceived?.Invoke($"[Terracotta] 本地 HTTP API：http://127.0.0.1:{port}/");
    }

    private async Task<int> WaitForPortAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(25);

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_portFile is not null && File.Exists(_portFile))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(_portFile, cancellationToken).ConfigureAwait(false);
                    using var document = JsonDocument.Parse(json);
                    if (document.RootElement.TryGetProperty("port", out var portElement) &&
                        portElement.TryGetInt32(out var port) &&
                        port is > 0 and <= 65535)
                    {
                        return port;
                    }
                }
                catch (IOException)
                {
                    // 文件刚创建时可能还没写完，重试。
                }
                catch (JsonException)
                {
                    // 同上。
                }
            }

            if (_process is { HasExited: true })
                throw BuildProcessExitException();

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }

        throw new TerracottaException(
            "联机核心启动超时（25 秒）。请检查安全软件是否拦截了 terracotta，或尝试以管理员身份运行启动器。",
            detail: LastProcessError());
    }

    private async Task WaitForWaitingAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_process is { HasExited: true })
                throw BuildProcessExitException();

            try
            {
                using var document = await GetJsonAsync("state", cancellationToken).ConfigureAwait(false);
                var state = GetString(document.RootElement, "state");
                if (string.Equals(state, "waiting", StringComparison.OrdinalIgnoreCase))
                    return;

                if (string.Equals(state, "exception", StringComparison.OrdinalIgnoreCase))
                {
                    var type = GetInt32(document.RootElement, "type");
                    throw new TerracottaException(MapException(type), detail: $"Terracotta 异常类型 {type}");
                }
            }
            catch (TerracottaException)
            {
                throw;
            }
            catch (HttpRequestException)
            {
                // HTTP 服务刚启动时可能尚未就绪。
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // HttpClient 超时，继续重试。
            }

            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        }

        throw new TerracottaException("联机核心已启动，但本地 API 在 15 秒内没有进入等待状态。");
    }

    private void StartPolling()
    {
        _pollCts?.Cancel();
        _pollCts?.Dispose();

        _pollCts = new CancellationTokenSource();
        var token = _pollCts.Token;
        _pollTask = Task.Run(() => PollLoopAsync(token), CancellationToken.None);
    }

    private async Task PollLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    using var document = await GetJsonAsync("state", cancellationToken).ConfigureAwait(false);
                    if (cancellationToken.IsCancellationRequested)
                        return;

                    ApplyState(document.RootElement);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (_process is { HasExited: true })
                    {
                        Publish(new TerracottaStatus(
                            TerracottaPhase.Failed,
                            BuildProcessExitException().Message,
                            Detail: ex.Message));
                        return;
                    }
                }

                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止。
        }
    }

    private void ApplyState(JsonElement root)
    {
        var state = GetString(root, "state");
        if (string.IsNullOrWhiteSpace(state))
            return;

        var room = FormatRoomCode(GetString(root, "room")) ?? _currentRoom;

        switch (state)
        {
            case "waiting":
                Publish(new TerracottaStatus(
                    TerracottaPhase.Waiting,
                    "等待操作…",
                    RoomCode: room));
                break;

            case "host-scanning":
                Publish(new TerracottaStatus(
                    TerracottaPhase.HostScanning,
                    "正在扫描 Minecraft 局域网世界，请先在游戏里对局域网开放。",
                    RoomCode: room));
                break;

            case "host-starting":
                _currentRoom = room;
                Publish(new TerracottaStatus(
                    TerracottaPhase.HostStarting,
                    "正在创建房间…",
                    RoomCode: room));
                break;

            case "host-ok":
            {
                _currentRoom = room;
                var friendJoined = GetProfileCount(root) > 1;
                Publish(new TerracottaStatus(
                    TerracottaPhase.HostReady,
                    friendJoined ? "好友已加入" : "房间已创建，等待好友加入",
                    RoomCode: room,
                    FriendJoined: friendJoined));
                break;
            }

            case "guest-connecting":
                Publish(new TerracottaStatus(
                    TerracottaPhase.GuestConnecting,
                    "正在连接房主…",
                    RoomCode: room));
                break;

            case "guest-starting":
                Publish(new TerracottaStatus(
                    TerracottaPhase.GuestStarting,
                    "正在建立 P2P 连接…",
                    RoomCode: room));
                break;

            case "guest-ok":
            {
                var address = FormatServerAddress(GetString(root, "url"));
                Publish(new TerracottaStatus(
                    TerracottaPhase.GuestReady,
                    "连接成功",
                    RoomCode: room,
                    ServerAddress: address));
                break;
            }

            case "exception":
            {
                var type = GetInt32(root, "type");
                Publish(new TerracottaStatus(
                    TerracottaPhase.Failed,
                    MapException(type),
                    RoomCode: room,
                    ExceptionType: type,
                    Detail: $"Terracotta 异常类型 {type}"));
                break;
            }

            default:
                Publish(new TerracottaStatus(
                    TerracottaPhase.Waiting,
                    $"联机核心状态：{state}",
                    RoomCode: room));
                break;
        }
    }

    private async Task HandleStartFailureAsync(Exception exception)
    {
        var terracottaException = exception as TerracottaException
                                  ?? new TerracottaException(exception.Message, exception);

        // 关键：启动流程中的任何异常都不能自动终止仍在运行的 Terracotta。
        // 例如 /state/scanning 的 HTTP 响应晚于 host-ok 到达时，旧逻辑会在这里
        // 调用 /panic，日志就表现为 host-ok 后立即 Killing EasyTier。
        // 只有进程确实已经退出时才清理残留句柄。
        if (!IsRunning && terracottaException is not TerracottaBinaryMissingException)
            await SafeStopCoreAsync().ConfigureAwait(false);

        Publish(new TerracottaStatus(
            TerracottaPhase.Failed,
            terracottaException.Message,
            Detail: terracottaException.Detail));
    }

    private async Task SafeStopCoreAsync()
    {
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogReceived?.Invoke($"[Terracotta] 清理进程失败：{ex.Message}");
        }
    }

    private async Task StopCoreAsync()
    {
        _intentionalStop = true;

        var pollCts = _pollCts;
        _pollCts = null;
        if (pollCts is not null)
        {
            try
            {
                pollCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 已释放。
            }
        }

        var pollTask = _pollTask;
        _pollTask = null;
        if (pollTask is not null)
        {
            try
            {
                await pollTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 正常停止。
            }
        }

        pollCts?.Dispose();

        var http = _http;
        _http = null;
        if (http is not null)
        {
            try
            {
                using var panicCts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
                using var response = await http
                    .GetAsync("panic?peaceful=true", panicCts.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 进程可能已经退出；下面仍会兜底 Kill。
            }

            http.Dispose();
        }

        var process = _process;
        _process = null;
        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);

                using var exitCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await process.WaitForExitAsync(exitCts.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 进程已经结束或无法结束，继续清理句柄。
            }

            process.Dispose();
        }

        if (_portFile is not null)
        {
            TryDeleteFile(_portFile);
            _portFile = null;
        }

        _currentRoom = null;
        _processError.Clear();

        Publish(new TerracottaStatus(TerracottaPhase.Idle, "未联机"));
    }

    private static string PublicNodeQuery()
        => "public_nodes=" + Uri.EscapeDataString(StablePublicNode1) +
           "&public_nodes=" + Uri.EscapeDataString(StablePublicNode2);

    private async Task SendCommandAsync(string relativeUrl, CancellationToken cancellationToken)
    {
        var http = _http ?? throw new TerracottaException("联机核心尚未启动。");

        try
        {
            using var response = await http.GetAsync(relativeUrl, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return;

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var reason = response.StatusCode == HttpStatusCode.BadRequest
                ? "房间码无效，或当前不在等待状态。"
                : $"联机核心返回 HTTP {(int)response.StatusCode}。";

            throw new TerracottaException(reason, detail: TrimForDisplay(body));
        }
        catch (HttpRequestException ex)
        {
            throw new TerracottaException(
                "无法连接联机核心的本地 API。请检查端口是否被占用，或安全软件是否拦截。",
                ex,
                LastProcessError());
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TerracottaException("联机核心响应超时。", ex, LastProcessError());
        }
    }

    private async Task<JsonDocument> GetJsonAsync(string relativeUrl, CancellationToken cancellationToken)
    {
        var http = _http ?? throw new TerracottaException("联机核心尚未启动。");

        using var response = await http.GetAsync(relativeUrl, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private void OnProcessOutput(object? sender, DataReceivedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Data))
            return;

        LogReceived?.Invoke("[Terracotta] " + e.Data);

        // 兜底：部分版本会直接向控制台输出房间码。
        var match = RoomCodeRegex.Match(e.Data);
        if (match.Success)
        {
            var room = FormatRoomCode(match.Groups["code"].Value);
            var phase = Status.Phase;
            var canApply = phase is TerracottaPhase.Starting or TerracottaPhase.Waiting
                or TerracottaPhase.HostScanning or TerracottaPhase.HostStarting;

            if (!string.IsNullOrWhiteSpace(room) && canApply)
            {
                _currentRoom = room;
                Publish(new TerracottaStatus(
                    TerracottaPhase.HostStarting,
                    "已读取到房间码，正在等待确认…",
                    RoomCode: room));
            }
        }
    }

    private void OnProcessError(object? sender, DataReceivedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Data))
            return;

        lock (_processError)
        {
            if (_processError.Length < 4000)
                _processError.AppendLine(e.Data);
        }

        LogReceived?.Invoke("[Terracotta] " + e.Data);
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        if (_intentionalStop || _disposed)
            return;

        // 旧进程的退出事件可能在新进程启动后才到达，忽略非当前进程。
        if (sender is Process exitedProcess && !ReferenceEquals(exitedProcess, _process))
            return;

        var exitCode = -1;
        try
        {
            exitCode = (sender as Process)?.ExitCode ?? _process?.ExitCode ?? -1;
        }
        catch (InvalidOperationException)
        {
            // 忽略。
        }

        var message = BuildProcessExitException(exitCode).Message;
        Publish(new TerracottaStatus(
            TerracottaPhase.Failed,
            message,
            Detail: LastProcessError()));
    }

    private TerracottaException BuildProcessExitException(int? exitCode = null)
    {
        var code = exitCode;
        if (code is null)
        {
            try
            {
                code = _process?.ExitCode;
            }
            catch (InvalidOperationException)
            {
                code = null;
            }
        }

        var reason = LastProcessError();
        var detail = string.IsNullOrWhiteSpace(reason)
            ? $"退出码 {code?.ToString() ?? "未知"}"
            : $"退出码 {code?.ToString() ?? "未知"}：{reason}";

        var hint = OperatingSystem.IsWindows()
            ? "如果提示缺少 Npcap / WinTun，请安装 Npcap 后重试。"
            : "请检查联机核心的依赖是否完整。";

        return new TerracottaException($"联机核心进程已退出。{hint}", detail: detail);
    }

    private string? LastProcessError()
    {
        lock (_processError)
        {
            var text = _processError.ToString().Trim();
            return string.IsNullOrWhiteSpace(text) ? null : TrimForDisplay(text);
        }
    }

    private static string MapException(int? type) => type switch
    {
        0 => "无法连接房主：房间已关闭或网络不可达。",
        1 => "与房主的连接中断。",
        2 => "加入方 EasyTier 崩溃。",
        3 => "房主 EasyTier 崩溃。",
        4 => "房主已退出存档，局域网服务器已关闭。",
        5 => "Npcap / 虚拟网卡不可用，请安装 Npcap 后重试。",
        _ => "联机出现问题，请稍后重试。",
    };

    private static string? FormatServerAddress(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        var value = WebUtility.UrlDecode(url.Trim());
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            value = value[7..];
        else if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            value = value[8..];

        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static int GetProfileCount(JsonElement root)
    {
        if (!root.TryGetProperty("profiles", out var profiles) ||
            profiles.ValueKind != JsonValueKind.Array)
        {
            return 0;
        }

        return profiles.GetArrayLength();
    }

    private static string? GetString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetInt32(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.TryGetInt32(out var number)
            ? number
            : null;

    private void Publish(TerracottaStatus status)
    {
        if (_disposed && status.Phase != TerracottaPhase.Idle)
            return;

        lock (_statusSync)
            _status = status;

        try
        {
            StatusChanged?.Invoke(status);
        }
        catch (Exception)
        {
            // UI 订阅者异常不能打断轮询线程。
        }
    }

    private static string TrimForDisplay(string value)
        => value.Length <= 1200 ? value : value[..1200] + "…";

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // 忽略。
        }
        catch (UnauthorizedAccessException)
        {
            // 忽略。
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(TerracottaProcessManager));
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 清理阶段不抛异常。
        }

        Dispose();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        try
        {
            _pollCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 忽略。
        }

        _pollCts?.Dispose();
        _pollCts = null;

        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // 忽略。
        }

        _process?.Dispose();
        _process = null;
        _http?.Dispose();
        _http = null;

        if (_portFile is not null)
        {
            TryDeleteFile(_portFile);
            _portFile = null;
        }

        // 不 Dispose _gate：如果退出时仍有 Start 流程在等待 / 释放它，
        // 释放信号量会让该流程抛 ObjectDisposedException；进程句柄已清理即可。
    }
}
