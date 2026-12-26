using SurvivalEngine;
using UnityEngine;

namespace Haven.Camp
{
    // 把地图上的管事角色连接到委托面板。
    [RequireComponent(typeof(Selectable))]
    public sealed class CampQuestSteward : MonoBehaviour
    {
        private Selectable _selectable; // 可交互对象
        // 取得交互所需的组件并建立绑定。
        private void Awake()
        {
            _selectable = GetComponent<Selectable>();
            _selectable.onUse += Interact;
        }

        // 由实际发起互动的角色打开面板。
        // player 为玩家对象。
        private void Interact(PlayerCharacter player)
        {
            // 联机时将交互限制在本机角色，避免远端玩家触发本地面板。
            if (Haven.Gameplay.SurvivalMultiplayerRuntime.IsActive() &&
                player != Haven.Gameplay.SurvivalMultiplayerRuntime.GetLocalPlayer())
                return;
            if (player && !player.IsDead() && Vector3.Distance(player.transform.position, transform.position) <= 3f)
                FindAnyObjectByType<CampQuestPanel>()?.Open();
        }

        // 管事离场时移除交互绑定。
        private void OnDestroy()
        {
            if (_selectable) _selectable.onUse -= Interact;
        }
    }
}
