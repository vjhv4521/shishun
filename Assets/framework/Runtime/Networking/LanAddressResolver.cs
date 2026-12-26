using System;
using System.Net;
using System.Net.Sockets;

namespace Haven.Networking
{
    // 选择可以提供给同一局域网玩家的 IPv4 地址。
    public static class LanAddressResolver
    {
        // 检查本机网络地址并选择可用的局域网地址。
        public static string ResolveIPv4()
        {
            try
            {
                IPAddress firstUsable = null; // 首个可用地址
                var addresses = Dns.GetHostEntry(Dns.GetHostName()).AddressList; // 地址集合
                // 过滤不适合局域网分享的地址，保留可用候选。
                foreach (var address in addresses)
                {
                    if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
                        continue;
                    var bytes = address.GetAddressBytes(); // IPv4 的四个字节
                    // 自动分配的链路本地地址不适合作为默认分享地址。
                    if (bytes[0] == 169 && bytes[1] == 254)
                        continue;
                    if (IsPrivateIPv4(bytes))
                        return address.ToString();
                    firstUsable ??= address;
                }
                return firstUsable?.ToString() ?? "127.0.0.1";
            }
            // 本机地址查询失败时走备用路径。
            catch (Exception)
            {
                return "127.0.0.1";
            }
        }

        // 通过地址字节判断是否处于私有网段。
        // bytes 为IPv4 的四个字节。
        public static bool IsPrivateIPv4(byte[] bytes)
        {
            if (bytes == null || bytes.Length != 4)
                return false;
            return bytes[0] == 10 ||
                   (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168);
        }
    }
}
