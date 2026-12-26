using UnityEngine;

namespace Haven.Camp
{
    // 管理地图中管事头顶的识别标志。
    public sealed class CampQuestNameplate : MonoBehaviour
    {
        // 在相机本帧移动完成后校正名牌方向。
        private void LateUpdate()
        {
            var camera = Camera.main; // 场景相机
            if (camera) transform.rotation = camera.transform.rotation;
        }
    }
}
