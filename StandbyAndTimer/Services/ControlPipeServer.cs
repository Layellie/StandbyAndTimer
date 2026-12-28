using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace StandbyAndTimer.Services;

/// <summary>
/// Lets another program of the same user (a status panel) read the state,
/// press the tray menu's switches and use the pages of settings. One client at
/// a time, one request per connection (<see cref="ControlProtocol"/>).
///
/// The app is elevated and the client need not be, so the pipe is open to this
/// user and administrators only, closed to the network, and a client that is
/// slow or sends too much is dropped. What needs administrator rights is only
/// done for a client that has them itself. Nothing runs while nobody connects.
/// </summary>
internal sealed class ControlPipeServer(string name, Func<ControlRequest, Task<ControlAnswer?>> handle) : IDisposable
{
    /// <summary>For the request, and again for the client to take the reply.</summary>
    internal TimeSpan ClientTimeout { get; init; } = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _stop = new();
    private Task _loop = Task.CompletedTask;

    /// <summary>False when the pipe could not be made; the app goes on without it.</summary>
    internal bool Start()
    {
        NamedPipeServerStream pipe;
        try
        {
            pipe = Create(name);
        }
        // UnauthorizedAccessException, IOException: another program holds the name.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or IdentityNotMappedException)
        {
            Logger.Warn($"Control pipe: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
        _loop = Task.Run(() => ServeAsync(pipe, _stop.Token));
        return true;
    }

    private static NamedPipeServerStream Create(string name)
    {
        using var user = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        // Deny comes first in the list Windows checks: no remote logon, whoever it is.
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));

        // FirstPipeInstance: fail rather than join a pipe another program made under this name.
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            inBufferSize: ControlProtocol.MaxRequestBytes, outBufferSize: 4096, security);
    }

    // The one instance is kept for the app's lifetime (Disconnect, then wait
    // again), so the name is never free for another program to take.
    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        await using (pipe.ConfigureAwait(false))
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                    await ServeClientAsync(pipe, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                // The client was too slow, or left in the middle.
                catch (Exception ex) when (ex is OperationCanceledException or IOException) { }

                try { pipe.Disconnect(); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
            }
        }
    }

    private async Task ServeClientAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        byte[] buffer = new byte[ControlProtocol.MaxRequestBytes + 1];
        int length = 0, end = -1;

        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            limit.CancelAfter(ClientTimeout);
            while (end < 0 && length < buffer.Length)
            {
                int read = await pipe.ReadAsync(buffer.AsMemory(length), limit.Token).ConfigureAwait(false);
                if (read == 0) return;   // left without a whole request
                end = Array.IndexOf(buffer, (byte)'\n', length, read);
                length += read;
            }
        }

        var request = end < 0 ? null : ControlProtocol.Parse(buffer.AsMemory(0, end));
        byte[] reply = request is null
            ? ControlProtocol.Error(ControlProtocol.BadRequest)
            : await AnswerAsync(request with { FromAdmin = IsAdministrator(pipe) }).ConfigureAwait(false);

        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            limit.CancelAfter(ClientTimeout);
            await pipe.WriteAsync(reply, limit.Token).ConfigureAwait(false);
            // Disconnect throws away what the client has not read yet: wait
            // until it closes its end. What it still sends is ignored.
            while (await pipe.ReadAsync(buffer, limit.Token).ConfigureAwait(false) > 0) { }
        }
    }

    // Asked of Windows, per request. A client that hides who it is (anonymous)
    // or cannot be asked has no rights here. UAC's restricted token of an
    // administrator does not count: IsInRole is false for it.
    private static bool IsAdministrator(NamedPipeServerStream pipe)
    {
        try
        {
            WindowsIdentity? client = null;
            // Only the token is taken as the client; the rest runs as this app.
            pipe.RunAsClient(() => client = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate));
            using (client) return client is not null && new WindowsPrincipal(client).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
                                      or System.Security.SecurityException)
        {
            Logger.Warn($"Control pipe: the client's rights could not be read: {ex.Message}");
            return false;
        }
    }

    private async Task<byte[]> AnswerAsync(ControlRequest request)
    {
        try
        {
            return await handle(request).ConfigureAwait(false) is { } answer
                ? ControlProtocol.Success(answer)
                : ControlProtocol.Error(ControlProtocol.Failed);
        }
        catch (Exception ex)   // a failed command must not end the loop
        {
            Logger.Error($"Control pipe: {request.Command}", ex);
            return ControlProtocol.Error(ControlProtocol.Failed);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _loop.Wait(TimeSpan.FromSeconds(1)); }
        catch (AggregateException ex) { Logger.Warn($"Control pipe stop: {ex.InnerException?.Message}"); }
        _stop.Dispose();
    }
}
