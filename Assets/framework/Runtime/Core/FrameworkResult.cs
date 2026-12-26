using System;

namespace Haven.Framework.Core
{
    // 记录故障来源、错误码和可否重试。
    public sealed class FrameworkError
    {
        // 组合诊断上下文，保留底层异常。
        // code（诊断代码）、message（消息内容）、module（模块）、retryable（是否允许重试）。
        // exception（捕获的异常）。
        public FrameworkError(string code, string message, string module, bool retryable = false, Exception exception = null)
        {
            Code = string.IsNullOrWhiteSpace(code) ? "UNKNOWN" : code;
            Message = message ?? string.Empty;
            Module = string.IsNullOrWhiteSpace(module) ? "Unknown" : module;
            Retryable = retryable;
            Exception = exception;
        }

        public string Code { get; } // 诊断代码
        public string Message { get; } // 消息内容
        public string Module { get; } // 模块
        public bool Retryable { get; } // 是否允许重试
        public Exception Exception { get; } // 捕获的异常

        // 生成供开发日志使用的错误摘要。
        public override string ToString()
        {
            return $"[{Module}/{Code}] {Message}";
        }
    }

    // 表示无需返回业务数据的操作结果。
    public readonly struct FrameworkResult
    {
        // 保存操作状态及相关错误。
        // succeeded（是否执行成功）、error（失败原因）。
        private FrameworkResult(bool succeeded, FrameworkError error)
        {
            Succeeded = succeeded;
            Error = error;
        }

        public bool Succeeded { get; } // 是否执行成功
        public FrameworkError Error { get; } // 失败原因

        // 构造无错误的完成结果。
        public static FrameworkResult Success()
        {
            return new FrameworkResult(true, null);
        }

        // 保留失败原因供上层处理。
        // error 为失败原因。
        public static FrameworkResult Failure(FrameworkError error)
        {
            if (error == null)
                throw new ArgumentNullException(nameof(error));
            return new FrameworkResult(false, error);
        }
    }

    // 把业务值与失败信息放在同一返回类型中。
    public readonly struct FrameworkResult<T>
    {
        // 按成功状态封装数据或错误。
        // succeeded（是否执行成功）、value（成功时返回的数据）、error（失败原因）。
        private FrameworkResult(bool succeeded, T value, FrameworkError error)
        {
            Succeeded = succeeded;
            Value = value;
            Error = error;
        }

        public bool Succeeded { get; } // 是否执行成功
        public T Value { get; } // 成功时返回的数据
        public FrameworkError Error { get; } // 失败原因

        // 携带有效业务值返回。
        // value 为成功时返回的数据。
        public static FrameworkResult<T> Success(T value)
        {
            return new FrameworkResult<T>(true, value, null);
        }

        // 失败时传递错误而非有效业务值。
        // error 为失败原因。
        public static FrameworkResult<T> Failure(FrameworkError error)
        {
            if (error == null)
                throw new ArgumentNullException(nameof(error));
            return new FrameworkResult<T>(false, default, error);
        }
    }
}
