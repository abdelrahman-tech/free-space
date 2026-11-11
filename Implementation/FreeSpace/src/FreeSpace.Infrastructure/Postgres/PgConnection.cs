using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;

namespace FreeSpace.Infrastructure.Postgres;

/// <summary>The transaction state the server reports with every ReadyForQuery message.</summary>
public enum PgTransactionStatus
{
    Idle,
    InTransaction,

    /// <summary>A statement failed inside a transaction; only ROLLBACK is accepted until it ends.</summary>
    Failed,
}

/// <summary>Everything a multi-statement simple-query script produced: one result per statement, and server notices.</summary>
public sealed record PgScriptResult(IReadOnlyList<PgResultSet> Results, IReadOnlyList<string> Notices);

/// <summary>
/// One PostgreSQL connection speaking protocol 3.0 over TCP (optionally TLS) with SCRAM-SHA-256 authentication.
/// Not thread-safe: a second concurrent command is rejected rather than interleaved.
/// A cancelled, timed-out or protocol-violating command poisons the connection (<see cref="IsBroken"/>) because
/// the stream position can no longer be trusted; the pool discards such connections.
/// </summary>
public sealed class PgConnection : IAsyncDisposable
{
    private readonly PgConnectionSettings _settings;
    private readonly PgMessageBuilder _builder = new();
    private readonly List<string> _notices = [];
    private Socket? _socket;
    private Stream? _stream;
    private int _processId;
    private int _secretKey;
    private int _busy;
    private bool _disposed;

    private PgConnection(PgConnectionSettings settings) => _settings = settings;

    public bool IsBroken { get; private set; }

    public PgTransactionStatus TransactionStatus { get; private set; } = PgTransactionStatus.Idle;

    public int ProcessId => _processId;

    /// <summary>Last moment the connection finished a command; the pool uses it to expire idle connections.</summary>
    internal DateTimeOffset LastUsedAt { get; set; } = DateTimeOffset.UtcNow;

    public static async Task<PgConnection> OpenAsync(PgConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        PgConnection connection = new(settings);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.ConnectionTimeout);
        try
        {
            await connection.ConnectAndAuthenticateAsync(timeout.Token).ConfigureAwait(false);
            return connection;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw new TimeoutException($"Connecting to {settings.Host}:{settings.Port} took longer than {settings.ConnectionTimeout.TotalSeconds:0.#} s.");
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Runs one statement with bind parameters through the extended protocol; the server infers parameter types.</summary>
    public async Task<PgResultSet> QueryAsync(string sql, IReadOnlyList<object?>? parameters = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        string?[] encoded = EncodeParameters(parameters);
        List<PgResultSet> results = await RunAsync(
            builder => BuildExtendedQuery(builder, sql, encoded),
            token => ReadUntilReadyAsync(token),
            cancellationToken).ConfigureAwait(false);
        return results.Count == 0 ? new PgResultSet([], [], 0) : results[^1];
    }

    /// <summary>Runs one statement and returns the affected-row count from the command tag.</summary>
    public async Task<int> ExecuteAsync(string sql, IReadOnlyList<object?>? parameters = null, CancellationToken cancellationToken = default)
        => (await QueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false)).RowsAffected;

    /// <summary>Runs several statements in one round trip (simple protocol, no parameters): migrations and SQL test scripts.</summary>
    public async Task<PgScriptResult> RunScriptAsync(string sql, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        List<PgResultSet> results = await RunAsync(
            builder =>
            {
                builder.Begin((byte)'Q');
                builder.WriteCString(sql);
                builder.End();
            },
            token => ReadUntilReadyAsync(token),
            cancellationToken).ConfigureAwait(false);
        return new PgScriptResult(results, _notices.ToArray());
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        IsBroken = true;
        if (_stream is not null && _socket is { Connected: true } && Volatile.Read(ref _busy) == 0)
        {
            try
            {
                _builder.Clear();
                _builder.Begin((byte)'X');
                _builder.End();
                using CancellationTokenSource grace = new(TimeSpan.FromSeconds(1));
                await _stream.WriteAsync(_builder.Written, grace.Token).ConfigureAwait(false);
                await _stream.FlushAsync(grace.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException or SocketException) { }
        }
        if (_stream is not null) await _stream.DisposeAsync().ConfigureAwait(false);
        _socket?.Dispose();
    }

    // ---------------------------------------------------------------- connect & authenticate

    private async Task ConnectAndAuthenticateAsync(CancellationToken cancellationToken)
    {
        (_socket, _stream) = await OpenTransportAsync(_settings, cancellationToken).ConfigureAwait(false);

        _builder.Clear();
        _builder.Begin(0);
        _builder.WriteInt32(PgProtocol.ProtocolVersion3);
        foreach ((string key, string value) in StartupParameters())
        {
            _builder.WriteCString(key);
            _builder.WriteCString(value);
        }
        _builder.WriteByte(0);
        _builder.End();
        await SendAsync(cancellationToken).ConfigureAwait(false);

        ScramSha256Client? scram = null;
        while (true)
        {
            BackendMessage message = await PgFraming.ReadMessageAsync(_stream!, cancellationToken).ConfigureAwait(false);
            switch ((char)message.Type)
            {
                case 'R':
                    scram = await HandleAuthenticationAsync(message.Payload, scram, cancellationToken).ConfigureAwait(false);
                    break;
                case 'K':
                    PgPayloadReader keyData = new(message.Payload);
                    _processId = keyData.ReadInt32();
                    _secretKey = keyData.ReadInt32();
                    break;
                case 'S':
                    VerifyParameterStatus(message.Payload);
                    break;
                case 'N':
                    break;
                case 'E':
                    throw PgException.FromFields(PgFraming.ParseErrorFields(message.Payload));
                case 'Z':
                    TransactionStatus = ParseTransactionStatus(message.Payload);
                    return;
                default:
                    throw new PgProtocolException($"Unexpected message '{(char)message.Type}' during startup.");
            }
        }
    }

    private IEnumerable<(string Key, string Value)> StartupParameters()
    {
        yield return ("user", _settings.Username);
        yield return ("database", _settings.Database);
        yield return ("application_name", _settings.ApplicationName);
        yield return ("client_encoding", "UTF8");
        yield return ("DateStyle", "ISO, YMD");
        yield return ("TimeZone", "UTC");
        yield return ("standard_conforming_strings", "on");
    }

    private async Task<ScramSha256Client?> HandleAuthenticationAsync(byte[] payload, ScramSha256Client? scram, CancellationToken cancellationToken)
    {
        PgPayloadReader reader = new(payload);
        int code = reader.ReadInt32();
        switch (code)
        {
            case 0:
                return scram;
            case 10:
                List<string> mechanisms = [];
                while (reader.Remaining > 0)
                {
                    string mechanism = reader.ReadCString();
                    if (mechanism.Length == 0) break;
                    mechanisms.Add(mechanism);
                }
                if (!mechanisms.Contains("SCRAM-SHA-256"))
                    throw new PgProtocolException("The server offers no supported SASL mechanism (SCRAM-SHA-256 is required).");
                scram = new ScramSha256Client(_settings.Password);
                byte[] initial = PgProtocol.Utf8.GetBytes(scram.ClientFirstMessage);
                _builder.Clear();
                _builder.Begin((byte)'p');
                _builder.WriteCString("SCRAM-SHA-256");
                _builder.WriteInt32(initial.Length);
                _builder.WriteBytes(initial);
                _builder.End();
                await SendAsync(cancellationToken).ConfigureAwait(false);
                return scram;
            case 11:
                if (scram is null) throw new PgProtocolException("SASLContinue arrived before SASL was negotiated.");
                string clientFinal = scram.CreateClientFinalMessage(reader.ReadRemainingAsString());
                _builder.Clear();
                _builder.Begin((byte)'p');
                _builder.WriteBytes(PgProtocol.Utf8.GetBytes(clientFinal));
                _builder.End();
                await SendAsync(cancellationToken).ConfigureAwait(false);
                return scram;
            case 12:
                if (scram is null) throw new PgProtocolException("SASLFinal arrived before SASL was negotiated.");
                scram.VerifyServerFinalMessage(reader.ReadRemainingAsString());
                return scram;
            case 3:
            case 5:
                throw new PgProtocolException("The server requested a clear-text or MD5 password exchange; only SCRAM-SHA-256 is accepted.");
            default:
                throw new PgProtocolException($"The server requested an unsupported authentication method (code {code}).");
        }
    }

    private static void VerifyParameterStatus(byte[] payload)
    {
        PgPayloadReader reader = new(payload);
        string name = reader.ReadCString();
        string value = reader.ReadCString();
        if (name == "client_encoding" && !string.Equals(value, "UTF8", StringComparison.OrdinalIgnoreCase))
            throw new PgProtocolException($"The server runs client_encoding '{value}', but UTF8 is required.");
    }

    private static async Task<(Socket Socket, Stream Stream)> OpenTransportAsync(PgConnectionSettings settings, CancellationToken cancellationToken)
    {
        Socket socket = new(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            await socket.ConnectAsync(settings.Host, settings.Port, cancellationToken).ConfigureAwait(false);
            Stream stream = new NetworkStream(socket, ownsSocket: false);
            if (settings.SslMode == PgSslMode.Require)
            {
                byte[] sslRequest = [0, 0, 0, 8, 0x04, 0xD2, 0x16, 0x2F];   // length 8, code 80877103
                await stream.WriteAsync(sslRequest, cancellationToken).ConfigureAwait(false);
                byte[] answer = new byte[1];
                await stream.ReadExactlyAsync(answer, cancellationToken).ConfigureAwait(false);
                if (answer[0] != (byte)'S') throw new PgProtocolException("TLS is required but the server does not support it.");
                SslStream tls = new(stream, leaveInnerStreamOpen: false, (_, _, _, errors) => settings.TrustServerCertificate || errors == SslPolicyErrors.None);
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = settings.Host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, cancellationToken).ConfigureAwait(false);
                stream = tls;
            }
            return (socket, new PgReadBufferedStream(stream));
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    // ---------------------------------------------------------------- command pipeline

    private async Task<T> RunAsync<T>(Action<PgMessageBuilder> buildRequest, Func<CancellationToken, Task<T>> readResponse, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsBroken) throw new InvalidOperationException("The connection is broken and cannot run commands.");
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("A command is already running on this connection; connections are not thread-safe.");
        try
        {
            _builder.Clear();
            _notices.Clear();
            try { buildRequest(_builder); }
            catch
            {
                _builder.Clear();   // nothing has reached the wire, so the connection stays healthy
                throw;
            }

            cancellationToken.ThrowIfCancellationRequested();   // before any byte is sent the stream is still in sync, so the connection stays usable

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_settings.CommandTimeout);
            try
            {
                await SendAsync(timeout.Token).ConfigureAwait(false);
                return await readResponse(timeout.Token).ConfigureAwait(false);
            }
            catch (PgException)
            {
                throw;   // the server answered with an error and then ReadyForQuery: the stream is consistent
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                IsBroken = true;
                await SendCancelRequestAsync().ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested) throw;
                throw new TimeoutException($"The command ran longer than {_settings.CommandTimeout.TotalSeconds:0.#} s and was cancelled.");
            }
            catch (Exception error) when (error is IOException or SocketException)
            {
                // The socket died under the command (server restart, failover, administrator termination). Report it in the client's
                // own vocabulary: callers map PgProtocolException to "database unavailable", but cannot be expected to know every
                // transport type, and a leaked IOException used to surface as an HTTP 500.
                IsBroken = true;
                throw new PgProtocolException("The connection to the database was lost.", error);
            }
            catch
            {
                IsBroken = true;
                throw;
            }
        }
        finally
        {
            LastUsedAt = DateTimeOffset.UtcNow;
            Volatile.Write(ref _busy, 0);
        }
    }

    private static void BuildExtendedQuery(PgMessageBuilder builder, string sql, string?[] parameters)
    {
        builder.Begin((byte)'P');                       // Parse: unnamed statement, parameter types left to the server
        builder.WriteCString(string.Empty);
        builder.WriteCString(sql);
        builder.WriteInt16(0);
        builder.End();

        builder.Begin((byte)'B');                       // Bind: unnamed portal, all parameters and results in text format
        builder.WriteCString(string.Empty);
        builder.WriteCString(string.Empty);
        builder.WriteInt16(0);
        builder.WriteInt16((short)parameters.Length);
        foreach (string? parameter in parameters)
        {
            if (parameter is null)
            {
                builder.WriteInt32(-1);
                continue;
            }
            byte[] bytes = PgProtocol.Utf8.GetBytes(parameter);
            builder.WriteInt32(bytes.Length);
            builder.WriteBytes(bytes);
        }
        builder.WriteInt16(0);
        builder.End();

        builder.Begin((byte)'D');                       // Describe the portal so row descriptions arrive
        builder.WriteByte((byte)'P');
        builder.WriteCString(string.Empty);
        builder.End();

        builder.Begin((byte)'E');                       // Execute with no row limit
        builder.WriteCString(string.Empty);
        builder.WriteInt32(0);
        builder.End();

        builder.Begin((byte)'S');                       // Sync: the server replies ReadyForQuery even after an error
        builder.End();
    }

    private static string?[] EncodeParameters(IReadOnlyList<object?>? parameters)
    {
        if (parameters is null || parameters.Count == 0) return [];
        if (parameters.Count > PgProtocol.MaximumParameterCount)
            throw new ArgumentException($"A statement accepts at most {PgProtocol.MaximumParameterCount} parameters.", nameof(parameters));
        string?[] encoded = new string?[parameters.Count];
        for (int index = 0; index < encoded.Length; index++) encoded[index] = PgParameterEncoder.Encode(parameters[index]);
        return encoded;
    }

    private async Task SendAsync(CancellationToken cancellationToken)
    {
        await _stream!.WriteAsync(_builder.Written, cancellationToken).ConfigureAwait(false);
        await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        _builder.Clear();
    }

    private async Task<List<PgResultSet>> ReadUntilReadyAsync(CancellationToken cancellationToken)
    {
        List<PgResultSet> results = [];
        IReadOnlyList<PgColumn> columns = [];
        List<string?[]> rows = [];
        PgException? error = null;
        while (true)
        {
            BackendMessage message = await PgFraming.ReadMessageAsync(_stream!, cancellationToken).ConfigureAwait(false);
            switch ((char)message.Type)
            {
                case '1' or '2' or '3' or 'n' or 's' or 'S' or 'A':
                    break;                                              // ParseComplete, BindComplete, CloseComplete, NoData, PortalSuspended, ParameterStatus, Notification
                case 'I':
                    results.Add(new PgResultSet([], [], 0));            // EmptyQueryResponse
                    break;
                case 'T':
                    columns = ParseRowDescription(message.Payload);
                    rows = [];
                    break;
                case 'D':
                    if (rows.Count >= _settings.MaximumRows)
                        throw new InvalidOperationException($"The query returned more than {_settings.MaximumRows} rows; add a filter or a LIMIT.");
                    rows.Add(ParseDataRow(message.Payload, columns.Count));
                    break;
                case 'C':
                    results.Add(new PgResultSet(columns, rows, ParseRowsAffected(message.Payload)));
                    columns = [];
                    rows = [];
                    break;
                case 'N':
                    _notices.Add(PgFraming.ParseErrorFields(message.Payload).GetValueOrDefault('M', string.Empty));
                    break;
                case 'E':
                    error ??= PgException.FromFields(PgFraming.ParseErrorFields(message.Payload));
                    break;
                case 'Z':
                    TransactionStatus = ParseTransactionStatus(message.Payload);
                    return error is null ? results : throw error;
                default:
                    throw new PgProtocolException($"Unexpected message '{(char)message.Type}' while reading a result.");
            }
        }
    }

    private static PgColumn[] ParseRowDescription(byte[] payload)
    {
        PgPayloadReader reader = new(payload);
        int count = reader.ReadInt16();
        if (count < 0) throw new PgProtocolException("A row description announced a negative column count.");
        PgColumn[] columns = new PgColumn[count];
        for (int index = 0; index < count; index++)
        {
            string name = reader.ReadCString();
            reader.ReadInt32();                                          // table OID
            reader.ReadInt16();                                          // attribute number
            uint typeOid = unchecked((uint)reader.ReadInt32());
            reader.ReadInt16();                                          // type size
            reader.ReadInt32();                                          // type modifier
            short format = reader.ReadInt16();
            if (format != 0) throw new PgProtocolException("The server sent a binary column although text was requested.");
            columns[index] = new PgColumn(name, typeOid);
        }
        return columns;
    }

    private static string?[] ParseDataRow(byte[] payload, int expectedColumns)
    {
        PgPayloadReader reader = new(payload);
        int count = reader.ReadInt16();
        if (count != expectedColumns) throw new PgProtocolException($"A data row has {count} values but {expectedColumns} columns were described.");
        string?[] values = new string?[count];
        for (int index = 0; index < count; index++)
        {
            int length = reader.ReadInt32();
            if (length == -1) continue;
            if (length < 0) throw new PgProtocolException("A data row announced a negative value length.");
            byte[] bytes = reader.ReadBytes(length);
            try { values[index] = PgProtocol.Utf8.GetString(bytes); }
            catch (System.Text.DecoderFallbackException error) { throw new PgProtocolException("The server sent a value that is not valid UTF-8.", error); }
        }
        return values;
    }

    private static int ParseRowsAffected(byte[] payload)
    {
        string tag = new PgPayloadReader(payload).ReadCString();
        int lastSpace = tag.LastIndexOf(' ');
        return lastSpace >= 0 && int.TryParse(tag.AsSpan(lastSpace + 1), out int affected) ? affected : 0;
    }

    private static PgTransactionStatus ParseTransactionStatus(byte[] payload)
    {
        if (payload.Length != 1) throw new PgProtocolException("A ReadyForQuery message has an unexpected size.");
        return (char)payload[0] switch
        {
            'I' => PgTransactionStatus.Idle,
            'T' => PgTransactionStatus.InTransaction,
            'E' => PgTransactionStatus.Failed,
            _ => throw new PgProtocolException("A ReadyForQuery message carries an unknown status."),
        };
    }

    /// <summary>Asks the server to abort whatever this backend is running, over a second connection (the only way the protocol allows).</summary>
    private async Task SendCancelRequestAsync()
    {
        try
        {
            using CancellationTokenSource grace = new(TimeSpan.FromSeconds(2));
            (Socket socket, Stream stream) = await OpenTransportAsync(_settings, grace.Token).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            using (socket)
            {
                PgMessageBuilder cancel = new();
                cancel.Begin(0);
                cancel.WriteInt32(PgProtocol.CancelRequestCode);
                cancel.WriteInt32(_processId);
                cancel.WriteInt32(_secretKey);
                cancel.End();
                await stream.WriteAsync(cancel.Written, grace.Token).ConfigureAwait(false);
                await stream.FlushAsync(grace.Token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or PgProtocolException or AuthenticationException) { }
    }
}
