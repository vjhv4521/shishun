using System;
using System.Collections;
using System.Collections.Generic;

namespace Haven.Framework.Core
{
    /// <summary>
    /// Executes nested enumerators while converting otherwise unhandled coroutine exceptions
    /// into an explicit failure callback.
    /// </summary>
    // 统一驱动嵌套迭代器并捕获协程推进中的异常。
    public static class SafeCoroutine
    {
        // 用栈保留父协程位置，子过程结束后从原处继续。
        // routine（协程过程）、failed（失败回调）。
        public static IEnumerator Run(IEnumerator routine, Action<Exception> failed)
        {
            if (routine == null)
                yield break;

            var stack = new Stack<IEnumerator>(); // 迭代器栈
            stack.Push(routine);

            // 栈顶是当前执行的迭代器，子过程退出后恢复父过程。
            while (stack.Count > 0)
            {
                var current = stack.Peek();
                bool movedNext; // 是否还有下一步
                object yielded = null; // 本次挂起对象

                try
                {
                    movedNext = current.MoveNext();
                    if (movedNext)
                        yielded = current.Current;
                }
                // 捕获推进时的异常，清理剩余迭代器。
                catch (Exception exception)
                {
                    DisposeStack(stack);
                    failed?.Invoke(exception);
                    yield break;
                }

                // 当前迭代器耗尽时先出栈并释放，再继续推进父过程。
                if (!movedNext)
                {
                    stack.Pop();
                    try
                    {
                        (current as IDisposable)?.Dispose();
                    }
                    // 释放当前迭代器失败时也要通知等待方。
                    catch (Exception exception)
                    {
                        DisposeStack(stack);
                        failed?.Invoke(exception);
                        yield break;
                    }
                    continue;
                }

                // 嵌套迭代器由当前栈继续推进，普通等待对象交还 Unity。
                if (yielded is IEnumerator nested)
                {
                    stack.Push(nested);
                    continue;
                }

                yield return yielded;
            }
        }

        // 按后进先出顺序释放尚未退出的迭代器。
        // stack 为迭代器栈。
        private static void DisposeStack(Stack<IEnumerator> stack)
        {
            // 从最内层开始清理仍持有的迭代器。
            while (stack.Count > 0)
            {
                try
                {
                    (stack.Pop() as IDisposable)?.Dispose();
                }
                // 收尾异常不能掩盖最初的失败。
                catch
                {
                    // Preserve the original coroutine exception.
                }
            }
        }
    }
}
