using System;
using UnityEngine;

namespace Haven.Framework.Core
{
    // 表示日志的严重程度。
    public enum GameLogLevel
    {
        Info, // 普通信息
        Warning, // 警告信息
        Error // 失败原因
    }

    // 携带模块、级别及定位故障所需的信息。
    public readonly struct GameLogEntry
    {
        // 记录当前事件的来源和诊断内容。
        // level（日志级别）、module（模块）、message（消息内容）、code（诊断代码）、correlationId（调用链标识）。
        // exception（捕获的异常）。
        public GameLogEntry(GameLogLevel level, string module, string message, string code, string correlationId, Exception exception)
        {
            TimestampUtc = DateTime.UtcNow;
            Level = level;
            Module = string.IsNullOrWhiteSpace(module) ? "Unknown" : module;
            Message = message ?? string.Empty;
            Code = code ?? string.Empty;
            CorrelationId = correlationId ?? string.Empty;
            Exception = exception;
        }

        public DateTime TimestampUtc { get; } // 协调世界时时间戳
        public GameLogLevel Level { get; } // 日志级别
        public string Module { get; } // 模块
        public string Message { get; } // 消息内容
        public string Code { get; } // 诊断代码
        public string CorrelationId { get; } // 调用链标识
        public Exception Exception { get; } // 捕获的异常

        // 按统一格式生成日志正文。
        public override string ToString()
        {
            var codePart = string.IsNullOrEmpty(Code) ? string.Empty : $"/{Code}"; // 错误码片段
            var correlationPart = string.IsNullOrEmpty(CorrelationId) ? string.Empty : $" correlation={CorrelationId}"; // 关联标识片段
            return $"[{TimestampUtc:O}] [{Module}{codePart}]{correlationPart} {Message}";
        }
    }

    // 隔离日志内容与具体输出渠道。
    public interface IGameLogSink
    {
        // 接收一条结构化日志。
        // entry 为日志条目。
        void Write(GameLogEntry entry);
    }

    // 将框架日志映射到 Unity 控制台。
    public sealed class UnityGameLogSink : IGameLogSink
    {
        // 按严重程度选择输出方法。
        // entry 为日志条目。
        public void Write(GameLogEntry entry)
        {
            var text = entry.ToString(); // 文本内容
            // 按严重程度区分普通、警告和错误输出。
            switch (entry.Level)
            {
                case GameLogLevel.Warning:
                    Debug.LogWarning(text);
                    break;
                case GameLogLevel.Error:
                    Debug.LogError(entry.Exception == null ? text : $"{text}\n{entry.Exception}");
                    break;
                default:
                    Debug.Log(text);
                    break;
            }
        }
    }

    // 给不同模块提供一致的日志入口。
    public static class GameLog
    {
        private static IGameLogSink _sink = new UnityGameLogSink(); // 日志输出端

        // 日志输出端。
        public static IGameLogSink Sink
        {
            get => _sink;
            set => _sink = value ?? throw new ArgumentNullException(nameof(value));
        }

        // 记录正常流程的关键节点。
        // module（模块）、message（消息内容）、code（诊断代码）、correlationId（调用链标识）。
        public static void Info(string module, string message, string code = null, string correlationId = null)
        {
            Sink.Write(new GameLogEntry(GameLogLevel.Info, module, message, code, correlationId, null));
        }

        // 记录可以继续运行的异常情况。
        // module（模块）、message（消息内容）、code（诊断代码）、correlationId（调用链标识）。
        public static void Warning(string module, string message, string code = null, string correlationId = null)
        {
            Sink.Write(new GameLogEntry(GameLogLevel.Warning, module, message, code, correlationId, null));
        }

        // 记录操作失败及关联异常。
        // module（模块）、message（消息内容）、code（诊断代码）、exception（捕获的异常）。
        // correlationId（调用链标识）。
        public static void Error(string module, string message, string code = null, Exception exception = null, string correlationId = null)
        {
            Sink.Write(new GameLogEntry(GameLogLevel.Error, module, message, code, correlationId, exception));
        }
    }
}
