using System.Runtime.CompilerServices;

// 允许框架测试直接核对网络层内部规则，无需向业务程序集公开。
[assembly: InternalsVisibleTo("Haven.Framework.Tests")]
