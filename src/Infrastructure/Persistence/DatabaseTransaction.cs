using System.Diagnostics;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MabiTool.Infrastructure;

// 该类型只在所属同步事务回调期间有效；模块不得保留它或执行外部 I/O。
public sealed class DatabaseTransaction
{
    private readonly SqliteConnection connection;
    private readonly SqliteTransaction transaction;
    private readonly CancellationToken cancellation;
    private readonly CancellationToken shutdown;
    private readonly TimeSpan hardLimit;
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly int threadId = Environment.CurrentManagedThreadId;
    private bool active = true;
    internal bool HasEvents { get; set; }
    /// <summary>所属存储的时钟；可靠通知的写入时间与按时间回收使用它。</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;
    /// <summary>所属存储；可靠通知按周期回收时使用它记录上次回收时刻。</summary>
    internal SqliteStore? Owner { get; init; }
    internal SqliteWriteTrace? Timing { get; }
    /// <summary>最近一次检查时的事务耗时；提交前检查后即为计入预算的耗时。</summary>
    internal TimeSpan CheckedElapsed { get; private set; }

    internal DatabaseTransaction(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellation,
        CancellationToken shutdown, SqliteWriteTrace? timing = null, TimeSpan? hardLimit = null)
    {
        this.connection = connection;
        this.transaction = transaction;
        this.cancellation = cancellation;
        this.shutdown = shutdown;
        this.hardLimit = hardLimit ?? SqliteStore.TransactionHardLimit;
        Timing = timing;
    }

    internal void Check()
    {
        if (!active) throw new InvalidOperationException("事务回调已经结束");
        if (Environment.CurrentManagedThreadId != threadId) throw new InvalidOperationException("事务只能由所属写入线程使用");
        cancellation.ThrowIfCancellationRequested();
        // CancelAsync 异步转发到链接令牌；提交和 SQL 检查直接读取原关闭信号。
        shutdown.ThrowIfCancellationRequested();
        var elapsed = Stopwatch.GetElapsedTime(started);
        CheckedElapsed = elapsed;
        // 设计预算只记录遥测；挂起上限拦截失控事务并整笔回滚。
        if (elapsed > hardLimit)
        {
            var error = new StorageException("storage.transactionBudgetExceeded", "写事务超过挂起上限，变更已回滚");
            error.Data["transactionElapsedMs"] = (long)elapsed.TotalMilliseconds; throw error;
        }
    }

    private SqliteCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        Check();
        var preparationStarted = Timing is null ? 0 : Stopwatch.GetTimestamp();
        try
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = 1;
            command.CommandText = sql;
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            return command;
        }
        finally
        {
            if (Timing is { } timing)
            {
                timing.SqlPrepareTicks += Stopwatch.GetTimestamp() - preparationStarted;
                timing.SqlCommands++;
            }
        }
    }

    public int Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        var executionStarted = Timing is null ? 0 : Stopwatch.GetTimestamp();
        int result;
        try { result = command.ExecuteNonQuery(); }
        finally { if (Timing is { } timing) timing.SqlExecuteTicks += Stopwatch.GetTimestamp() - executionStarted; }
        Check();
        return result;
    }

    public object? Scalar(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        var executionStarted = Timing is null ? 0 : Stopwatch.GetTimestamp();
        object? result;
        try { result = command.ExecuteScalar(); }
        finally { if (Timing is { } timing) timing.SqlExecuteTicks += Stopwatch.GetTimestamp() - executionStarted; }
        Check();
        return result is DBNull ? null : result;
    }

    /// <summary>
    /// 执行一条整份写入大文档的语句：<paramref name="document"/> 是 UTF-8 文本，直接从给定内存绑定为 TEXT（由 SQLite 复制），
    /// 不先复制成托管数组；其余参数为文本。每次变化都整份写入的大文档用它，调用方可复用同一块缓冲，不在大对象堆上留下短命数组。
    /// </summary>
    public int ExecuteDocument(string sql, string documentName, ReadOnlySpan<byte> document, params (string Name, string Value)[] parameters)
    {
        Check();
        var preparationStarted = Timing is null ? 0 : Stopwatch.GetTimestamp();
        var db = connection.Handle ?? throw new InvalidOperationException("数据库连接没有打开");
        var rc = raw.sqlite3_prepare_v2(db, sql, out var statement);
        using (statement)
        {
            if (rc != raw.SQLITE_OK) SqliteException.ThrowExceptionForRC(rc, db);
            Bind(statement, documentName, raw.sqlite3_bind_text(statement, Index(statement, documentName), document), db);
            foreach (var (name, value) in parameters) Bind(statement, name, raw.sqlite3_bind_text(statement, Index(statement, name), value), db);
            var executionStarted = Stopwatch.GetTimestamp();
            if (Timing is { } prepared) { prepared.SqlPrepareTicks += executionStarted - preparationStarted; prepared.SqlCommands++; }
            try { rc = raw.sqlite3_step(statement); }
            finally { if (Timing is { } timing) timing.SqlExecuteTicks += Stopwatch.GetTimestamp() - executionStarted; }
            if (rc != raw.SQLITE_DONE) SqliteException.ThrowExceptionForRC(rc, db);
        }
        Check();
        return raw.sqlite3_changes(db);

        static int Index(sqlite3_stmt statement, string name) =>
            raw.sqlite3_bind_parameter_index(statement, name) is > 0 and var index ? index : throw new ArgumentException($"语句没有参数 {name}", nameof(name));
        static void Bind(sqlite3_stmt statement, string name, int result, sqlite3 db)
        {
            if (result != raw.SQLITE_OK) SqliteException.ThrowExceptionForRC(result, db);
        }
    }

    internal void End() => active = false;
}
