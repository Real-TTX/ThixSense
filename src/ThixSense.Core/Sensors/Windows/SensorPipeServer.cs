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
/// longer than 64 KB or malformed ends that client only.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SensorPipeServer
{
    private const int MaxInstances = 8;

    /// <summary>
    /// Serves until <paramref name="cancellationToken"/>. <paramref name="creator"/>: the account that gets full rights besides SYSTEM and the
    /// Administrators – the console host of a developer runs as a user and needs them to create the second instance (null under the SCM).
    /// </summary>
    public static async Task RunAsync(string pipeName, Func<ServiceState> state, SecurityIdentifier? creator, CancellationToken cancellationToken)
    {
        var clients = new List<Task>();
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
            clients.Add(Task.Run(() => ServeAsync(pipe, state, cancellationToken), CancellationToken.None));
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

    private static async Task ServeAsync(NamedPipeServerStream pipe, Func<ServiceState> state, CancellationToken cancellationToken)
    {
        await using var _ = pipe;
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await ReadLineAsync(reader, cancellationToken).ConfigureAwait(false);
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
            // the client left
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
