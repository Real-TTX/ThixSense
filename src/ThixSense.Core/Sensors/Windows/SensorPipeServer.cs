using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using ThixSense.Core.Infrastructure;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// The server side of the pipe "ThixSense.Sensors" (research §4.4): created with <see cref="NamedPipeServerStreamAcl"/> – network denied,
/// SYSTEM and Administrators full, Authenticated Users read/write (the protocol is read-only: any local user may read the values) – and with
/// FirstPipeInstance (when another process already owns the name it is never served under it: retried every 30 s). Several clients, each on its
/// own task; they only read the immutable <see cref="ServiceState"/> the host publishes, so they never multiply hardware access. A request line
/// longer than 64 KB or malformed ends that client only. No account can take the pipe from the others: a client that sends nothing for
/// <see cref="IdleTimeout"/> (more than the longest polling interval) is ended, up to <see cref="MaxInstances"/> clients are served, and one
/// account (its SID, known after its first request) holds at most <see cref="ClientsPerAccount"/> of them.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SensorPipeServer
{
    public const int MaxInstances = 64;

    /// <summary>How long a client may send nothing before it is ended (the app polls at least every 10 s).</summary>
    public static TimeSpan IdleTimeout { get; internal set; } = TimeSpan.FromSeconds(30);

    /// <summary>How many clients one account may hold at once (a running ThixSense needs one, a status query a second for a moment).</summary>
    public static int ClientsPerAccount { get; internal set; } = 8;

    /// <summary>
    /// Serves until <paramref name="cancellationToken"/>. <paramref name="creator"/>: the account that gets full rights besides SYSTEM and the
    /// Administrators – the console host of a developer runs as a user and needs them to create the second instance (null under the SCM).
    /// </summary>
    public static async Task RunAsync(string pipeName, Func<ServiceState> state, SecurityIdentifier? creator, CancellationToken cancellationToken)
    {
        var clients = new List<Task>();
        var accounts = new AccountCounter(ClientsPerAccount);
        var holdsName = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, MaxInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | (holdsName ? PipeOptions.None : PipeOptions.FirstPipeInstance), 0, 0, CreateSecurity(creator));
            }
            catch (UnauthorizedAccessException)
            {
                // the first instance: somebody else owns the name – never serve under it; a later one: our own rights are missing
                Log.Warning(holdsName
                    ? $"The pipe {pipeName} refused another instance (rights of the creator)"
                    : $"The pipe name {pipeName} is taken by another process – trying again in 30 s");
                await Delay(TimeSpan.FromSeconds(holdsName ? 1 : 30), cancellationToken);
                continue;
            }
            catch (IOException)
            {
                // every instance is busy
                await Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
                continue;
            }

            holdsName = true;
            try
            {
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                continue;
            }

            clients.RemoveAll(task => task.IsCompleted);
            clients.Add(Task.Run(() => ServeAsync(pipe, state, accounts, cancellationToken), CancellationToken.None));
        }

        await Task.WhenAll(clients).ConfigureAwait(false);
    }

    /// <summary>The pipe's DACL: D:(D;;FA;;;NU)(A;;FA;;;SY)(A;;FA;;;BA)(A;;RW;;;AU) [+ the creator full].</summary>
    public static PipeSecurity CreateSecurity(SecurityIdentifier? creator)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        if (creator is not null)
        {
            security.AddAccessRule(new PipeAccessRule(creator, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        return security;
    }

    private static async Task ServeAsync(NamedPipeServerStream pipe, Func<ServiceState> state, AccountCounter accounts, CancellationToken cancellationToken)
    {
        await using var _ = pipe;
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        string? account = null;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string? line;
                using (var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    // a client that sends nothing for too long ends here (OperationCanceledException below)
                    idle.CancelAfter(IdleTimeout);
                    line = await ReadLineAsync(reader, idle.Token).ConfigureAwait(false);
                }

                if (account is null && line is not null)
                {
                    // the account is known once the client wrote (impersonation needs a read); one account too many: this client ends
                    var client = AccountOf(pipe);
                    if (!accounts.TryEnter(client))
                    {
                        Log.Warning($"The pipe refused another client of {client}: it holds {ClientsPerAccount} already");
                        return;
                    }

                    account = client;
                }

                var (answer, close) = SensorProtocol.Answer(line, state());
                if (answer is not null)
                {
                    await writer.WriteLineAsync(answer.AsMemory(), cancellationToken).ConfigureAwait(false);
                }

                if (close)
                {
                    return;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // the client left, or was silent too long
        }
        finally
        {
            if (account is not null)
            {
                accounts.Leave(account);
            }
        }
    }

    /// <summary>The SID of the client's account (impersonated for a moment; "?" when the client allows no impersonation – those share one count).</summary>
    private static string AccountOf(NamedPipeServerStream pipe)
    {
        try
        {
            string? sid = null;
            pipe.RunAsClient(() =>
            {
                using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
                sid = identity.User?.Value;
            });
            return sid ?? "?";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                              or InvalidOperationException)
        {
            return "?";
        }
    }

    /// <summary>How many clients each account holds (thread-safe: the clients run on their own tasks).</summary>
    private sealed class AccountCounter(int limit)
    {
        private readonly Dictionary<string, int> _clients = new(StringComparer.Ordinal);

        public bool TryEnter(string account)
        {
            lock (_clients)
            {
                var count = _clients.GetValueOrDefault(account);
                if (count >= limit)
                {
                    return false;
                }

                _clients[account] = count + 1;
                return true;
            }
        }

        public void Leave(string account)
        {
            lock (_clients)
            {
                if (_clients.TryGetValue(account, out var count) && count > 1)
                {
                    _clients[account] = count - 1;
                    return;
                }

                _clients.Remove(account);
            }
        }
    }

    /// <summary>A line of at most <see cref="SensorProtocol.MaxRequestLength"/> characters (longer: the rest is not read, the client is ended).</summary>
    private static async Task<string?> ReadLineAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        var buffer = new char[1];
        while (await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) == 1)
        {
            if (buffer[0] == '\n')
            {
                return line.ToString().TrimEnd('\r');
            }

            if (line.Length >= SensorProtocol.MaxRequestLength)
            {
                return new string('x', SensorProtocol.MaxRequestLength + 1);
            }

            line.Append(buffer[0]);
        }

        return line.Length > 0 ? line.ToString() : null;
    }

    private static async Task Delay(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
