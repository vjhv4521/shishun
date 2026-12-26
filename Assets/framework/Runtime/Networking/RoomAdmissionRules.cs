namespace Haven.Networking
{
    // 保存接纳与否及其理由。
    public readonly struct RoomAdmissionDecision
    {
        // 记录本次接纳判断的结果。
        // accepted（是否接受）、errorCode（错误码）、errorMessage（错误说明）。
        public RoomAdmissionDecision(bool accepted, string errorCode, string errorMessage)
        {
            Accepted = accepted;
            ErrorCode = errorCode ?? string.Empty;
            ErrorMessage = errorMessage ?? string.Empty;
        }

        public bool Accepted { get; } // 是否接受
        public string ErrorCode { get; } // 错误码
        public string ErrorMessage { get; } // 错误说明
    }

    // 在建立会话前统一检查协议和人数限制。
    public static class RoomAdmissionRules
    {
        // 先核对协议兼容性，再根据现有人数决定是否接纳。
        // clientProtocolVersion（客户端协议版本）、serverProtocolVersion（服务端协议版本）。
        // connectionCountIncludingCandidate（包含申请者的连接数）、maximumPlayers（房间人数上限）。
        public static RoomAdmissionDecision Evaluate(
            int clientProtocolVersion,
            int serverProtocolVersion,
            int connectionCountIncludingCandidate,
            int maximumPlayers)
        {
            if (clientProtocolVersion != serverProtocolVersion)
            {
                return new RoomAdmissionDecision(
                    false,
                    "NETWORK_PROTOCOL_MISMATCH",
                    $"Client protocol {clientProtocolVersion} does not match server protocol {serverProtocolVersion}.");
            }
            // 传入人数已经包括正在申请的连接，恰好达到上限仍可通过。
            if (connectionCountIncludingCandidate > maximumPlayers)
            {
                return new RoomAdmissionDecision(
                    false,
                    "NETWORK_SERVER_FULL",
                    $"The room is full ({maximumPlayers} players maximum).");
            }
            return new RoomAdmissionDecision(true, string.Empty, string.Empty);
        }
    }
}
