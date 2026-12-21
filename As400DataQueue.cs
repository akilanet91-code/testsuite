using System.Data.Odbc;

namespace TestFlow;

/// <summary>
/// IBM i data queues through the SQL services QSYS2.RECEIVE_DATA_QUEUE and QSYS2.SEND_DATA_QUEUE_BINARY,
/// using the "IBM i Access ODBC Driver" (installed with IBM i Access Client Solutions - Windows Application Package).
/// </summary>
public sealed class As400DataQueue : IMqTransport
{
    readonly OdbcConnection con;
    readonly string library, requestQueue, replyQueue;

    public As400DataQueue(string connectionString, string library, string requestQueue, string replyQueue)
    {
        this.library = Name(library, "Library");
        this.requestQueue = Name(requestQueue, "Request queue");
        this.replyQueue = Name(replyQueue, "Reply queue");
        con = new OdbcConnection(connectionString);
        try { con.Open(); }
        catch { con.Dispose(); throw; }
    }

    static string Name(string value, string what)
    {
        var v = (value ?? "").Trim().ToUpperInvariant();
        if (v.Length is 0 or > 10) throw new InvalidOperationException($"Stub (MQ): {what} must be 1 to 10 characters");
        return v;
    }

    public byte[]? Receive(int waitSeconds)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText =
            "SELECT MESSAGE_DATA_BINARY FROM TABLE(QSYS2.RECEIVE_DATA_QUEUE(" +
            "DATA_QUEUE => CAST(? AS VARCHAR(10)), DATA_QUEUE_LIBRARY => CAST(? AS VARCHAR(10)), " +
            $"WAIT_TIME => {Math.Max(0, waitSeconds)})) AS T";
        cmd.CommandTimeout = waitSeconds + 30;
        cmd.Parameters.Add("q", OdbcType.VarChar, 10).Value = requestQueue;
        cmd.Parameters.Add("l", OdbcType.VarChar, 10).Value = library;
        using var rd = cmd.ExecuteReader();
        return rd.Read() && !rd.IsDBNull(0) ? (byte[])rd.GetValue(0) : null;
    }

    public void Send(byte[] message, string? key)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText =
            "CALL QSYS2.SEND_DATA_QUEUE_BINARY(MESSAGE_DATA => CAST(? AS BLOB(64512)), " +
            "DATA_QUEUE => CAST(? AS VARCHAR(10)), DATA_QUEUE_LIBRARY => CAST(? AS VARCHAR(10))" +
            (key == null ? "" : ", KEY_DATA => CAST(? AS VARCHAR(256))") + ")";
        cmd.CommandTimeout = 30;
        cmd.Parameters.Add("m", OdbcType.VarBinary, message.Length).Value = message;
        cmd.Parameters.Add("q", OdbcType.VarChar, 10).Value = replyQueue;
        cmd.Parameters.Add("l", OdbcType.VarChar, 10).Value = library;
        if (key != null) cmd.Parameters.Add("k", OdbcType.VarChar, 256).Value = key;
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => con.Dispose();
}
