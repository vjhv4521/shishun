using System;
using Haven.Framework.Core;

namespace Haven.Hotfix.Flow
{
    // 区分启动、大厅、加载及游戏中的流程阶段。
    public enum GameFlowState
    {
        Boot, // 启动阶段
        MainMenu, // 主菜单
        Lobby, // 大厅
        Room, // 房间阶段
        LoadingGame, // 正在加载游戏
        InGame, // 对局进行中
        ReturningToLobby // 返回大厅中
    }

    // 携带切换前后的流程状态，供其他模块同步。
    public readonly struct GameFlowStateChanged
    {
        // 保存此次流程切换的起点和终点。
        // previous（切换前的阶段）、current（当前值）。
        public GameFlowStateChanged(GameFlowState previous, GameFlowState current)
        {
            Previous = previous;
            Current = current;
        }

        public GameFlowState Previous { get; } // 切换前的阶段
        public GameFlowState Current { get; } // 当前流程阶段
    }

    // 统一判断游戏流程能否进入目标状态。
    public interface IGameFlowService
    {
        GameFlowState Current { get; } // 当前流程阶段
        // 只判断转换条件，不应用变更。
        // target 为目标流程阶段。
        bool CanTransition(GameFlowState target);
        // 尝试切换并返回能否完成。
        // target 为目标流程阶段。
        bool TryTransition(GameFlowState target);
    }

    // 以允许的状态转换约束大厅与游戏之间的跳转。
    public sealed class GameFlowService : IGameFlowService
    {
        private readonly IEventBus _events; // 事件总线

        // 接入流程变化通知渠道。
        // events 为事件总线。
        public GameFlowService(IEventBus events)
        {
            _events = events ?? throw new ArgumentNullException(nameof(events));
        }

        public GameFlowState Current { get; private set; } = GameFlowState.Boot; // 当前流程阶段

        // 按当前阶段列出允许的目标状态。
        // target 为目标流程阶段。
        public bool CanTransition(GameFlowState target)
        {
            if (target == Current)
                return false;
            // 加载失败允许退回房间或大厅，正常开局则必须经过加载阶段。
            return Current switch
            {
                GameFlowState.Boot => target == GameFlowState.MainMenu,
                GameFlowState.MainMenu => target == GameFlowState.Lobby,
                GameFlowState.Lobby => target == GameFlowState.Room || target == GameFlowState.MainMenu,
                GameFlowState.Room => target == GameFlowState.LoadingGame || target == GameFlowState.Lobby || target == GameFlowState.MainMenu,
                GameFlowState.LoadingGame => target == GameFlowState.InGame || target == GameFlowState.Room ||
                                             target == GameFlowState.Lobby || target == GameFlowState.MainMenu,
                GameFlowState.InGame => target == GameFlowState.ReturningToLobby || target == GameFlowState.MainMenu,
                GameFlowState.ReturningToLobby => target == GameFlowState.Lobby || target == GameFlowState.InGame ||
                                                  target == GameFlowState.MainMenu,
                _ => false
            };
        }

        // 拒绝非法跳转，在有效状态变化后发布事件。
        // target 为目标流程阶段。
        public bool TryTransition(GameFlowState target)
        {
            // 非法跳转不改变当前阶段，也不发送状态变化事件。
            if (!CanTransition(target))
            {
                GameLog.Warning("GameFlow", $"Rejected transition {Current} -> {target}.", "FLOW_INVALID_TRANSITION");
                return false;
            }

            var previous = Current; // 切换前的阶段
            Current = target;
            _events.Publish(new GameFlowStateChanged(previous, target));
            GameLog.Info("GameFlow", $"State changed {previous} -> {target}.", "FLOW_CHANGED");
            return true;
        }
    }
}
