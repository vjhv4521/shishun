using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Haven.Framework.Bootstrap;
using Haven.Framework.Services;
using SurvivalEngine;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace Haven.Gameplay
{
    // 将网络身份映射到原生角色，区分输入、模拟和远端显示。
    [DisallowMultipleComponent]
    public sealed class NetworkSurvivalPlayerAdapter : MonoBehaviour, INetworkPlayerSimulation
    {
        private const string WorldSceneName = "WorldGenMap"; // 世界场景名称

        [SerializeField] private MonoBehaviour[] _gameplayBehaviours = Array.Empty<MonoBehaviour>(); // 参与模拟的脚本

        private PlayerCharacter _character; // 角色实例
        private Rigidbody _rigidbody; // 物理刚体
        private Collider[] _colliders; // 碰撞体集合
        private Animator _animator; // 动画控制器
        private ISurvivalCommandRouter _router; // 命令路由
        private SurvivalWorldNetworkBridge _worldBridge; // 世界数据桥接
        private Coroutine _initializeRoutine; // 初始化协程
        private bool _isServer; // 是否服务端
        private bool _isOwner; // 是否为拥有者
        private bool _initialized; // 已初始化状态
        private int _playerId = -1; // 玩家编号

        public bool IsReady => _initialized && _worldBridge && _character; // 是否就绪
        public bool IsLocalOwner => _isOwner; // 是否由本机控制
        public bool IsServerAuthority => _isServer; // 是否有服务端权限
        public int PlayerId => _playerId; // 玩家编号

        // 收集角色物理组件、动画器和控制脚本。
        private void Awake()
        {
            _character = GetComponent<PlayerCharacter>();
            _rigidbody = GetComponent<Rigidbody>();
            _colliders = GetComponentsInChildren<Collider>(true);
            _animator = GetComponentInChildren<Animator>(true);
            SetDormant();
        }

        // 登记后续按角色身份启停的玩法组件。
        // behaviours 为行为组件集合。
        public void ConfigureGameplayBehaviours(MonoBehaviour[] behaviours)
        {
            _gameplayBehaviours = behaviours ?? Array.Empty<MonoBehaviour>();
        }

        // 按连接归属建立角色并等待地图可用。
        // isServer（是否服务端）、isOwner（是否为拥有者）、playerId（玩家编号）、router（命令路由）。
        public void InitializeNetworkRole(bool isServer, bool isOwner, int playerId, ISurvivalCommandRouter router)
        {
            _isServer = isServer;
            _isOwner = isOwner;
            _playerId = playerId;
            _router = router;
            if (_initialized)
            {
                EnableForRole();
                if (_isOwner)
                    BindLocalPresentation();
                return;
            }
            if (_initializeRoutine == null)
                _initializeRoutine = StartCoroutine(InitializeWhenWorldReady());
        }

        // 把本机输入转换为世界水平面移动向量。
        public Vector3 CaptureWorldMovement()
        {
            // 角色未就绪、暂停或非本机拥有时都输出零向量。
            if (!IsReady || !_isOwner || !_character.IsControlsEnabled() ||
                (TheGame.Get() && TheGame.Get().IsPaused()))
                return Vector3.zero;

            var keyboard = Keyboard.current; // 键盘
            if (keyboard == null)
                return Vector3.zero;
            // 将相反方向的按键相减，得到左右和前后两个输入分量。
            var input = new Vector2(
                (keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f),
                (keyboard.wKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed ? 1f : 0f));
            var camera = Camera.main; // 场景相机
            var forward = camera ? camera.transform.forward : Vector3.forward; // 前向向量
            // 去掉相机俯仰造成的高度分量，再按地面方向组合移动。
            var right = camera ? camera.transform.right : Vector3.right;
            forward.y = 0f;
            right.y = 0f;
            forward.Normalize();
            right.Normalize();
            return Vector3.ClampMagnitude(right * input.x + forward * input.y, 1f);
        }

        // 让权威角色消费同步来的方向。
        // movement 为世界移动向量。
        public void ApplyServerMovement(Vector3 movement)
        {
            if (!IsReady || !_isServer)
                return;
            _character.SetNetworkMoveInput(movement);
        }

        // 提取可向其他玩家公开的动作和装备。
        public SurvivalPublicPlayerSnapshot CapturePublicState()
        {
            var equipped = _character && _character.EquipData != null
                ? _character.EquipData.GetEquippedWeapon()?.item_id
                : string.Empty;
            return new SurvivalPublicPlayerSnapshot
            {
                PlayerId = _playerId,
                Position = transform.position,
                Rotation = transform.rotation,
                IsMoving = _character && _character.IsMoving(),
                IsBusy = _character && _character.IsBusy(),
                IsDead = _character && _character.IsDead(),
                Health = _character && _character.Attributes
                    ? _character.Attributes.GetAttributeValue(AttributeType.Health) : 0f,
                EquippedItemId = equipped ?? string.Empty
            };
        }

        // 按公开数据更新观察者看到的角色。
        // state 为远端玩家的公开状态。
        public void ApplyPublicState(SurvivalPublicPlayerSnapshot state)
        {
            // 只应用指向此角色的公开信息，避免多人同屏时串用动画。
            if (!_initialized || state.PlayerId != _playerId || _isServer)
                return;
            // NetworkTransform owns position and rotation interpolation; the public state only drives visuals.
            if (_animator)
            {
                _animator.enabled = true;
                SetAnimatorBool("Move", state.IsMoving);
                SetAnimatorBool("Death", state.IsDead);
            }
            if (!_isOwner)
                PlayerData.Get().GetPlayerCharacter(_playerId).attributes[AttributeType.Health] = state.Health;
            ApplyVisibleEquipment(state.EquippedItemId);
        }

        // 从本机拥有的权威角色执行指定意图。
        // command（生存操作意图）、errorCode（输出的错误码）、message（消息内容）。
        public bool ExecuteServerCommand(SurvivalCommand command, out string errorCode, out string message)
        {
            errorCode = GameplayErrorCodes.InvalidRequest;
            message = "无效的生存操作。";
            if (!IsReady || !_isServer)
                return false;
            return SurvivalCommandRouting.Execute(_character, command, out errorCode, out message);
        }

        // 取得属于当前角色的完整视图。
        // revision 为状态修订号。
        public SurvivalSnapshot CaptureSnapshot(long revision)
        {
            return IsReady && _isServer
                ? _worldBridge.CaptureSnapshot(_playerId, revision)
                : SurvivalSnapshot.Empty;
        }

        // 把较新的世界和私人信息应用到本机。
        // snapshot 为当前生存快照。
        public void ApplySnapshot(SurvivalSnapshot snapshot)
        {
            // 非拥有者不接收私人背包，服务端也不使用客户端快照覆盖权威状态。
            if (!IsReady || !_isOwner || _isServer || snapshot.LocalPlayerId != _playerId)
                return;
            _worldBridge.ApplySnapshot(snapshot);
        }

        // 离线时解除绑定并恢复组件状态。
        public void ShutdownNetworkRole()
        {
            if (_initializeRoutine != null)
                StopCoroutine(_initializeRoutine);
            _initializeRoutine = null;
            if (_character)
            {
                _character.ClearNetworkMoveInput();
                _character.SetNetworkLocalInputOnly(false);
                _character.DisableControls();
                _character.DisableMovement();
            }
            _initialized = false;
            _router = null;
            SetDormant();
        }

        // 等待场景依赖齐备后安排出生点及操作权限。
        private IEnumerator InitializeWhenWorldReady()
        {
            // A network avatar is spawned in the lobby. Waiting for a guest must not consume
            // the world-initialization timeout before the host starts the game.
            // 等待联机会话开始，避免在单机环境绑定网络角色。
            while (!SurvivalMultiplayerRuntime.IsActive())
                yield return null;
            var deadline = Time.realtimeSinceStartup + 60f; // 等待截止时刻
            Scene world = default; // 当前地图场景
            // 按帧检查世界与角色初始化前提，超过期限停止等待。
            while (Time.realtimeSinceStartup < deadline)
            {
                world = SceneManager.GetSceneByName(WorldSceneName);
                if (world.IsValid() && world.isLoaded && PlayerData.Get() != null && TheGame.Get() != null)
                    break;
                yield return null;
            }

            // 等待超过上限时停止初始化，避免缺少世界对象时继续绑定。
            if (!world.IsValid() || !world.isLoaded || PlayerData.Get() == null || !_character)
            {
                Debug.LogError($"[Haven] Network player {_playerId} could not initialize because {WorldSceneName} was not ready.");
                _initializeRoutine = null;
                yield break;
            }

            _character.player_id = Mathf.Max(0, _playerId);
            MoveToWorldSpawn(world);
            _worldBridge = SurvivalWorldNetworkBridge.GetOrCreate(world, _isServer);
            // 桥接实例不可用时中止本次角色接入，避免应用到错误的世界。
            if (!_worldBridge)
            {
                Debug.LogError("[Haven] Multiplayer world has invalid interaction IDs; refusing to start the session.");
                var context = GameBootstrap.Instance?.Context;
                if (context != null && context.Services.TryResolve<INetworkService>(out var network))
                    network.Disconnect();
                _initializeRoutine = null;
                yield break;
            }
            EnableForRole();
            if (_isOwner)
                BindLocalPresentation();
            _worldBridge.Register(this);
            _initialized = true;
            _initializeRoutine = null;
        }

        // 将角色放到当前地图的出生位置。
        // world 为当前地图场景。
        private void MoveToWorldSpawn(Scene world)
        {
            if (gameObject.scene != world)
                SceneManager.MoveGameObjectToScene(gameObject, world);

            var spawn = Vector3.zero; // 出生点
            // 排除自身和其他网络副本，查找地图中的出生参考。
            foreach (var candidate in FindObjectsByType<PlayerCharacter>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (candidate == _character || candidate.gameObject.scene != world ||
                    candidate.GetComponent<NetworkSurvivalPlayerAdapter>())
                    continue;
                spawn = candidate.transform.position;
                candidate.gameObject.SetActive(false);
                break;
            }
            var offset = new Vector3((_playerId % 2) * 1.5f, 0f, (_playerId / 2) * 1.5f); // 相对偏移
            if (_isServer)
                transform.position = spawn + offset;
        }

        // 按拥有者和服务端身份启用组件。
        private void EnableForRole()
        {
            // 服务器保留实际物理和玩法模拟，其他实例按归属选择输入或展示。
            if (_isServer)
            {
                // 为权威角色启用需要执行的玩法行为。
                foreach (var behaviour in _gameplayBehaviours)
                {
                    if (behaviour)
                        behaviour.enabled = true;
                }
                if (_rigidbody)
                {
                    _rigidbody.isKinematic = false;
                    _rigidbody.detectCollisions = true;
                }
                SetColliders(true);
                _character.move_enabled = true;
                _character.SetNetworkLocalInputOnly(false);
                _character.EnableMovement();
                // 只有本地拥有者可以用本机控制器驱动角色。
                if (_isOwner)
                    _character.EnableControls();
                else
                    _character.DisableControls();
                _character.SetNetworkMoveInput(Vector3.zero);
            }
            else
            {
                EnableBehaviour<PlayerCharacterInventory>();
                // 普通客户端只给本机角色开放输入，其他角色由网络更新表现。
                if (_isOwner)
                {
                    EnableBehaviour<PlayerCharacter>();
                    _character.move_enabled = true;
                    _character.SetNetworkLocalInputOnly(true);
                    _character.DisableMovement();
                    _character.EnableControls();
                }
                if (_rigidbody)
                {
                    _rigidbody.isKinematic = true;
                    _rigidbody.detectCollisions = false;
                }
                SetColliders(false);
            }

            if (_animator)
                _animator.enabled = true;
        }

        // 将本机角色接入摄像机与界面。
        private void BindLocalPresentation()
        {
            var camera = TheCamera.Get(); // 场景相机
            if (camera)
                camera.follow_target = gameObject;
        }

        // 地图尚未就绪时暂停角色活动。
        private void SetDormant()
        {
            // 逐个停用模拟行为，保留适配器本身。
            foreach (var behaviour in _gameplayBehaviours)
            {
                if (behaviour && behaviour != this)
                    behaviour.enabled = false;
            }
            if (_rigidbody)
            {
                _rigidbody.isKinematic = true;
                _rigidbody.detectCollisions = false;
                _rigidbody.linearVelocity = Vector3.zero;
            }
            SetColliders(false);
            if (_animator)
                _animator.enabled = false;
        }

        // 集中控制指定行为组件的启用状态。
        private void EnableBehaviour<T>() where T : Behaviour
        {
            var behaviour = GetComponent<T>(); // 行为组件
            if (behaviour)
                behaviour.enabled = true;
        }

        // 统一切换角色碰撞体。
        // value 为开关状态。
        private void SetColliders(bool value)
        {
            // 同步切换角色碰撞体。
            foreach (var collider in _colliders ?? Array.Empty<Collider>())
            {
                if (collider)
                    collider.enabled = value;
            }
        }

        // 将状态写入对应动画布尔参数。
        // parameter（参数名称）、value（开关状态）。
        private void SetAnimatorBool(string parameter, bool value)
        {
            // 只设置动画器中确实存在的布尔参数。
            foreach (var item in _animator.parameters)
            {
                if (item.type == AnimatorControllerParameterType.Bool && item.name == parameter)
                {
                    _animator.SetBool(parameter, value);
                    break;
                }
            }
        }

        // 同步其他玩家能看到的装备表现。
        // itemId 为物品标识。
        private void ApplyVisibleEquipment(string itemId)
        {
            if (!_character || _character.EquipData == null)
                return;
            var current = _character.EquipData.GetEquippedWeapon();
            if (string.Equals(current?.item_id, itemId, StringComparison.Ordinal))
                return;
            if (current != null)
                _character.EquipData.UnequipItem(_character.EquipData.GetEquippedWeaponSlot());
            var data = ItemData.Get(itemId);
            if (data && data.type == ItemType.Equipment)
                _character.EquipData.EquipItem(data.equip_slot, data.id, data.durability, "net-visible-" + _playerId);
        }
    }

    // 维护本局网络角色和命令转发入口。
    public static class SurvivalMultiplayerRuntime
    {
        // 判定当前是否处于多人会话。
        public static bool IsActive()
        {
            var context = GameBootstrap.Instance?.Context;
            return context != null && context.Services.TryResolve<IRoomService>(out var room) &&
                   (room.Current.Phase == RoomPhase.Loading || room.Current.Phase == RoomPhase.InGame);
        }

        // 区分拥有模拟权的主机与普通客户端。
        public static bool IsHostAuthority()
        {
            var context = GameBootstrap.Instance?.Context;
            return context != null && context.Services.TryResolve<INetworkHostService>(out var host) && host.IsHosting;
        }

        // 定位由本机输入控制的角色。
        public static PlayerCharacter GetLocalPlayer()
        {
            // 从已加载的模拟组件中查找本机拥有者。
            foreach (var behaviour in UnityEngine.Object.FindObjectsByType<NetworkSurvivalPlayerAdapter>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                INetworkPlayerSimulation simulation = behaviour; // 角色模拟器
                if (simulation.IsLocalOwner && simulation.IsReady)
                    return behaviour.GetComponent<PlayerCharacter>();
            }
            return null;
        }

        // 为指定角色查找命令路由。
        // source 为角色所在的游戏对象。
        public static ISurvivalCommandRouter GetRouter(GameObject source)
        {
            if (!source)
                return null;
            // 在来源角色上查找实现命令路由的组件。
            foreach (var behaviour in source.GetComponents<MonoBehaviour>())
            {
                if (behaviour is ISurvivalCommandRouter router)
                    return router;
            }
            return null;
        }
    }

    // 把原生玩法操作翻译成可传输的请求。
    public static class SurvivalCommandRouting
    {
        // 将原生背包引用转换成跨进程可识别的容器类别。
        // owner（所属对象）、inventory（物品容器）。
        public static SurvivalInventoryKind ToKind(PlayerCharacterInventory owner, InventoryData inventory)
        {
            if (!owner || inventory == null)
                return SurvivalInventoryKind.None;
            if (ReferenceEquals(inventory, owner.InventoryData))
                return SurvivalInventoryKind.Inventory;
            if (ReferenceEquals(inventory, owner.EquipData))
                return SurvivalInventoryKind.Equipment;
            if (ReferenceEquals(inventory, owner.BagData))
                return SurvivalInventoryKind.Bag;
            return SurvivalInventoryKind.None;
        }

        // 网络路由接管时通知原生逻辑跳过本地结算。
        // character（角色实例）、command（生存操作意图）。
        public static bool TrySubmit(PlayerCharacter character, SurvivalCommand command)
        {
            var router = character ? SurvivalMultiplayerRuntime.GetRouter(character.gameObject) : null; // 命令路由
            if (router == null)
                return false;
            // 路由接管后由回执和快照驱动结果，不在发起端再结算一次。
            if (router.ShouldRouteCommands)
                router.Submit(command);
            return router.BlockLocalCommands;
        }

        // 按命令类型选择权威执行入口。
        // character（角色实例）、command（生存操作意图）、errorCode（错误码）、message（消息内容）。
        public static bool Execute(PlayerCharacter character, SurvivalCommand command,
            out string errorCode, out string message)
        {
            errorCode = GameplayErrorCodes.InvalidRequest;
            message = "无法执行该操作。";
            if (!character || command.Type == SurvivalCommandType.None)
                return false;
            if (character.IsDead())
                return Failure(GameplayErrorCodes.InvalidRequest, "角色已死亡，不能执行该操作。", out errorCode, out message);

            // 按意图重新查找本局对象，服务器独立判断距离、槽位和材料。
            switch (command.Type)
            {
                case SurvivalCommandType.MoveTo:
                    if (!IsFinite(command.Position) ||
                        Vector3.Distance(character.transform.position, command.Position) > 50f)
                        return Failure(GameplayErrorCodes.OutOfRange, "移动目标无效或距离过远。", out errorCode, out message);
                    character.MoveTo(command.Position);
                    return Success(out errorCode, out message);

                case SurvivalCommandType.Interact:
                {
                    var selectable = Selectable.GetByUID(command.TargetUid); // 可交互对象
                    if (!selectable || selectable.gameObject.scene != character.gameObject.scene ||
                        !selectable.CanBeInteracted())
                        return Failure(GameplayErrorCodes.NotFound, "目标已经不存在或无法交互。", out errorCode, out message);
                    if (!selectable.IsInUseRange(character))
                        return Failure(GameplayErrorCodes.OutOfRange, "请走近目标再交互。", out errorCode, out message);
                    character.InteractDirect(selectable, selectable.GetClosestInteractPoint(character.GetInteractCenter()));
                    return Success(out errorCode, out message);
                }

                case SurvivalCommandType.Attack:
                {
                    var target = Selectable.GetByUID(command.TargetUid)?.Destructible;
                    // 核对攻击目标是否还在同一场景，随后使用服务器位置判断距离。
                    if (!target || target.gameObject.scene != character.gameObject.scene ||
                        !character.Combat.CanAttack(target))
                        return Failure(GameplayErrorCodes.NotFound, "目标已经无法攻击。", out errorCode, out message);
                    if (!character.Combat.IsAttackTargetInRange(target))
                        return Failure(GameplayErrorCodes.OutOfRange, "目标超出近战范围。", out errorCode, out message);
                    character.AttackDirect(target);
                    return Success(out errorCode, out message);
                }

                case SurvivalCommandType.InventoryMove:
                {
                    var source = ResolveInventory(character, command.SourceInventory); // 角色所在的游戏对象
                    var target = ResolveInventory(character, command.TargetInventory); // 目标容器
                    if (source == null || target == null || command.SourceSlot < 0 || command.TargetSlot < 0 ||
                        command.SourceSlot >= source.size || command.TargetSlot >= target.size ||
                        (ReferenceEquals(source, target) && command.SourceSlot == command.TargetSlot))
                        return Failure(GameplayErrorCodes.InvalidRequest, "背包格位置无效。", out errorCode, out message);
                    var sourceItem = source.GetInventoryItem(command.SourceSlot); // 来源物品
                    var targetItem = target.GetInventoryItem(command.TargetSlot); // 目标物品
                    if (sourceItem == null)
                        return Failure(GameplayErrorCodes.NotFound, "源背包格已经为空。", out errorCode, out message);
                    var sourceData = ItemData.Get(sourceItem.item_id); // 原始数据
                    if (!sourceData || (target.type == InventoryType.Bag && sourceData.IsBag()))
                        return Failure(GameplayErrorCodes.InvalidRequest, "物品不能放进目标背包。", out errorCode, out message);
                    // 拆出单件和移动整组的数量语义不同，需要分别处理。
                    if (command.Quantity == 1 && sourceItem.quantity > 1 && targetItem == null &&
                        source.type != InventoryType.Equipment && target.type != InventoryType.Equipment)
                    {
                        source.RemoveItemAt(command.SourceSlot, 1);
                        target.AddItemAt(sourceItem.item_id, command.TargetSlot, 1, sourceItem.durability,
                            UniqueID.GenerateUniqueID());
                        return Success(out errorCode, out message);
                    }
                    if (command.Quantity != 0)
                        return Failure(GameplayErrorCodes.InvalidQuantity, "拆分数量无效。", out errorCode, out message);
                    // 装备格对物品类型有额外限制，不能沿用普通背包的堆叠规则。
                    if (target.type == InventoryType.Equipment)
                    {
                        if (sourceData.type != ItemType.Equipment || sourceData.equip_slot != (EquipSlot)command.TargetSlot)
                            return Failure(GameplayErrorCodes.InvalidRequest, "物品不能装备在该位置。", out errorCode, out message);
                        character.Inventory.EquipItem(source, command.SourceSlot);
                    }
                    else if (source.type == InventoryType.Equipment)
                        character.Inventory.UnequipItemTo(target, (EquipSlot)command.SourceSlot, command.TargetSlot);
                    // 同类物品优先核对堆叠上限，超量时不能继续合并。
                    else if (targetItem != null && sourceItem.item_id == targetItem.item_id)
                    {
                        if (sourceItem.quantity + targetItem.quantity > sourceData.inventory_max)
                            return Failure(GameplayErrorCodes.InvalidQuantity, "目标堆叠已满。", out errorCode, out message);
                        character.Inventory.CombineItems(source, command.SourceSlot, target, command.TargetSlot);
                    }
                    else
                        character.Inventory.SwapItems(source, command.SourceSlot, target, command.TargetSlot);
                    return Success(out errorCode, out message);
                }

                case SurvivalCommandType.InventoryAction:
                    return ExecuteInventoryAction(character, command, out errorCode, out message);

                case SurvivalCommandType.Craft:
                {
                    var craft = CraftData.Get(command.DataId); // 制作物品
                    if (!craft || craft.GetItem() == null || !character.Crafting.CanCraft(craft))
                        return Failure(GameplayErrorCodes.InsufficientItems, "配方或材料条件不满足。", out errorCode, out message);
                    character.Crafting.StartCraftingOrBuilding(craft);
                    return Success(out errorCode, out message);
                }

                case SurvivalCommandType.Build:
                {
                    var craft = CraftData.Get(command.DataId); // 制作物品
                    if (!craft || craft.GetConstruction() == null || !character.Crafting.CanCraft(craft))
                        return Failure(GameplayErrorCodes.InsufficientItems, "建筑配方或材料条件不满足。", out errorCode, out message);
                    // 用距离平方核对十个世界单位的上限，避免开方并拒绝非法坐标。
                    if (!IsFinite(command.Position) || !IsFinite(command.Rotation) ||
                        (command.Position - character.transform.position).sqrMagnitude > 100f)
                        return Failure(GameplayErrorCodes.OutOfRange, "建造位置距离角色过远。", out errorCode, out message);
                    character.Crafting.CraftBuildMode(craft);
                    var preview = character.Crafting.GetCurrentBuildable(); // 放置预览
                    if (!preview)
                        return Failure(GameplayErrorCodes.InvalidPlacement, "建筑预览创建失败。", out errorCode, out message);
                    preview.transform.rotation = command.Rotation;
                    preview.SetBuildPositionTemporary(command.Position);
                    // 预览对象只用于检查落点是否合法，未通过时不能消耗材料。
                    if (!preview.CheckIfCanBuild())
                    {
                        character.Crafting.CancelCrafting();
                        return Failure(GameplayErrorCodes.InvalidPlacement, "建筑位置有碰撞或地形不合适。", out errorCode, out message);
                    }
                    var constructionCount = PlayerData.Get().built_constructions.Count; // 建造数量
                    character.Crafting.StartCraftBuilding(command.Position);
                    // 同时核对制作状态和建筑数量，兼容立即完成与延时建造。
                    if (!character.Crafting.IsCrafting() &&
                        PlayerData.Get().built_constructions.Count == constructionCount)
                    {
                        character.Crafting.CancelCrafting();
                        return Failure(GameplayErrorCodes.InvalidPlacement, "建造未能开始。", out errorCode, out message);
                    }
                    return Success(out errorCode, out message);
                }

                case SurvivalCommandType.QuestAction:
                    return ExecuteQuestAction(character, command, out errorCode, out message);
            }

            return false;
        }

        // 将委托操作交给服务端规则验证。
        // character（角色实例）、command（生存操作意图）、errorCode（错误码）、message（消息内容）。
        private static bool ExecuteQuestAction(PlayerCharacter character, SurvivalCommand command,
            out string errorCode, out string message)
        {
            return SurvivalCampQuestAuthority.Execute(character, command, out errorCode, out message);
        }

        // 按容器与槽位执行物品移动、使用或装备。
        // character（角色实例）、command（生存操作意图）、errorCode（错误码）、message（消息内容）。
        private static bool ExecuteInventoryAction(PlayerCharacter character, SurvivalCommand command,
            out string errorCode, out string message)
        {
            var inventory = ResolveInventory(character, command.SourceInventory); // 物品容器
            var item = inventory?.GetInventoryItem(command.SourceSlot);
            var data = ItemData.Get(item?.item_id);
            if (inventory == null || item == null || !data)
                return Failure(GameplayErrorCodes.NotFound, "物品已经不存在。", out errorCode, out message);

            // 按动作名称执行已确认有效的库存操作。
            switch (command.ActionId)
            {
                case "equip":
                    character.Inventory.EquipItem(inventory, command.SourceSlot);
                    break;
                case "unequip":
                    character.Inventory.UnequipItem((EquipSlot)command.SourceSlot);
                    break;
                case "eat":
                    character.Inventory.EatItem(inventory, command.SourceSlot);
                    break;
                case "drop":
                    character.Inventory.DropItem(inventory, command.SourceSlot);
                    break;
                default:
                {
                    var action = data.actions.FirstOrDefault(candidate => candidate && candidate.name == command.ActionId); // 执行动作
                    if (!action)
                        return Failure(GameplayErrorCodes.NotFound, "物品操作不存在。", out errorCode, out message);
                    return Failure(GameplayErrorCodes.InvalidRequest,
                        "该扩展物品操作暂不支持远程执行。", out errorCode, out message);
                }
            }
            return Success(out errorCode, out message);
        }

        // 从发起人自己的容器集合查找背包。
        // character（角色实例）、kind（类别）。
        private static InventoryData ResolveInventory(PlayerCharacter character, SurvivalInventoryKind kind)
        {
            return kind switch
            {
                SurvivalInventoryKind.Inventory => character.InventoryData,
                SurvivalInventoryKind.Equipment => character.EquipData,
                SurvivalInventoryKind.Bag => character.Inventory.BagData,
                _ => null
            };
        }

        // 逐分量过滤非法位置或方向。
        // value 为待检查的数值。
        private static bool IsFinite(Vector3 value)
        {
            return float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
        }

        // 排除无穷值和非数值。
        // value 为待检查的数值。
        private static bool IsFinite(Quaternion value)
        {
            return float.IsFinite(value.x) && float.IsFinite(value.y) &&
                   float.IsFinite(value.z) && float.IsFinite(value.w) &&
                   value.x * value.x + value.y * value.y + value.z * value.z + value.w * value.w > 0.5f;
        }

        // 回传操作成功信息。
        // errorCode（输出的错误码）、message（消息内容）。
        private static bool Success(out string errorCode, out string message)
        {
            errorCode = string.Empty;
            message = "操作已由房主确认。";
            return true;
        }

        // 回传操作被拒绝的原因。
        // code（诊断代码）、reason（原因说明）、errorCode（输出的错误码）、message（消息内容）。
        private static bool Failure(string code, string reason, out string errorCode, out string message)
        {
            errorCode = code;
            message = reason;
            return false;
        }
    }

    // 在原生世界与网络快照之间同步地图和私人状态。
    [DisallowMultipleComponent]
    public sealed class SurvivalWorldNetworkBridge : MonoBehaviour
    {
        private readonly HashSet<NetworkSurvivalPlayerAdapter> _players = new HashSet<NetworkSurvivalPlayerAdapter>(); // 玩家集合
        private readonly HashSet<string> _appliedRemoved = new HashSet<string>(StringComparer.Ordinal); // 已应用移除记录
        private bool _isServer; // 是否服务端
        private bool _validated; // 校验结果
        private bool _validIds; // 有效对象标识

        // 取得本场景共享桥接实例，缺失时再建立。
        // world（当前地图场景）、isServer（是否服务端）。
        public static SurvivalWorldNetworkBridge GetOrCreate(Scene world, bool isServer)
        {
            var bridge = FindAnyObjectByType<SurvivalWorldNetworkBridge>(); // 桥接实例
            if (!bridge)
            {
                var root = new GameObject("[SurvivalWorldNetworkBridge]"); // 根节点
                SceneManager.MoveGameObjectToScene(root, world);
                bridge = root.AddComponent<SurvivalWorldNetworkBridge>();
            }
            bridge._isServer |= isServer;
            if (!bridge._validated)
            {
                bridge._validIds = bridge.ValidateUniqueIds(world);
                bridge._validated = true;
            }
            if (!bridge._validIds)
                return null;
            // 只有客户端需要停用本地世界推进，主机保留权威模拟。
            if (!bridge._isServer)
                DisableClientWorldAuthority(world);
            return bridge;
        }

        // 登记参与同步的角色及世界权限。
        // player 为玩家对象。
        public void Register(NetworkSurvivalPlayerAdapter player)
        {
            if (player)
                _players.Add(player);
        }

        // 组合公共物体和指定角色私有库存。
        // localPlayerId（本机玩家编号）、revision（状态修订号）。
        public SurvivalSnapshot CaptureSnapshot(int localPlayerId, long revision)
        {
            var data = PlayerData.Get(); // 世界存档数据
            var playerData = data.GetPlayerCharacter(localPlayerId); // 玩家数据
            return new SurvivalSnapshot
            {
                SchemaVersion = 1,
                Revision = revision,
                LocalPlayerId = localPlayerId,
                Day = data.day,
                DayTime = data.day_time,
                // 金币、背包与属性只从本次接收者的角色数据中提取。
                Gold = playerData.gold,
                PrivateInventory = CaptureInventory(localPlayerId),
                PrivateAttributes = playerData.attributes.Select(pair => new SurvivalAttributeSnapshot
                {
                    Type = (int)pair.Key,
                    Value = pair.Value
                }).ToArray(),
                // 对其他玩家只采集可公开的表现，不携带他们的背包。
                Players = _players.Where(player => player && player.IsReady)
                    .Select(player => player.CapturePublicState()).ToArray(),
                RemovedObjectUids = data.removed_objects.Where(pair => pair.Value > 0).Select(pair => pair.Key).ToArray(),
                HiddenObjectUids = data.hidden_objects.Where(pair => pair.Value > 0).Select(pair => pair.Key).ToArray(),
                WorldInts = data.unique_ids.Select(pair => new SurvivalStringIntSnapshot { Key = pair.Key, Value = pair.Value }).ToArray(),
                WorldFloats = data.unique_floats.Select(pair => new SurvivalStringFloatSnapshot { Key = pair.Key, Value = pair.Value }).ToArray(),
                WorldStrings = data.unique_strings.Select(pair => new SurvivalStringSnapshot { Key = pair.Key, Value = pair.Value }).ToArray(),
                // 掉落物依靠唯一编号恢复，同一物品类型可以有多个独立实例。
                DroppedItems = data.dropped_items.Values.Select(item => new SurvivalDroppedItemSnapshot
                {
                    Uid = item.uid,
                    ItemId = item.item_id,
                    Scene = item.scene,
                    Position = item.pos,
                    Quantity = item.quantity,
                    Durability = item.durability
                }).ToArray(),
                // 建造物还需同步旋转，保证不同客户端看到相同朝向。
                Constructions = data.built_constructions.Values.Select(item => new SurvivalConstructionSnapshot
                {
                    Uid = item.uid,
                    DataId = item.construction_id,
                    Scene = item.scene,
                    Position = item.pos,
                    Rotation = item.rot,
                    Durability = item.durability
                }).ToArray(),
                SceneObjects = data.scene_objects.Values.Select(item => new SurvivalSceneObjectSnapshot
                {
                    Uid = item.uid,
                    Scene = item.scene,
                    Position = item.pos,
                    Rotation = item.rot
                }).ToArray()
            };
        }

        // 分阶段还原静态、动态对象与玩家物资。
        // snapshot 为当前生存快照。
        public void ApplySnapshot(SurvivalSnapshot snapshot)
        {
            // 世界状态只向接收方应用，禁止使用镜像数据回写权威端。
            if (_isServer || !snapshot.HasState)
                return;
            var data = PlayerData.Get(); // 世界存档数据
            data.day = snapshot.Day;
            data.day_time = snapshot.DayTime;
            var playerData = data.GetPlayerCharacter(snapshot.LocalPlayerId); // 玩家数据
            playerData.gold = snapshot.Gold;
            playerData.attributes.Clear();
            // 恢复仅属于接收者的角色属性。
            foreach (var attribute in snapshot.PrivateAttributes ?? Array.Empty<SurvivalAttributeSnapshot>())
                playerData.attributes[(AttributeType)attribute.Type] = attribute.Value;
            ApplyInventory(snapshot.LocalPlayerId, snapshot.PrivateInventory);
            ReplaceWorldData(data, snapshot);
            ApplyRemovedObjects(snapshot.RemovedObjectUids);
            ApplySceneObjects(snapshot.SceneObjects);
            ApplyDynamicItems(snapshot.DroppedItems);
            ApplyConstructions(snapshot.Constructions);
            // 依次应用可向所有玩家公开的状态。
            foreach (var publicPlayer in snapshot.Players ?? Array.Empty<SurvivalPublicPlayerSnapshot>())
            {
                // 按编号匹配实际角色，不能依赖网络数组顺序。
                foreach (var player in _players)
                {
                    if (player && player.PlayerId == publicPlayer.PlayerId)
                        player.ApplyPublicState(publicPlayer);
                }
            }
        }

        // 采集角色各类容器的槽位内容。
        // playerId 为玩家编号。
        private static SurvivalInventorySlotSnapshot[] CaptureInventory(int playerId)
        {
            var result = new List<SurvivalInventorySlotSnapshot>();
            AddInventory(result, InventoryData.Get(InventoryType.Inventory, playerId), SurvivalInventoryKind.Inventory);
            AddInventory(result, InventoryData.GetEquip(InventoryType.Equipment, playerId), SurvivalInventoryKind.Equipment);
            var character = PlayerCharacter.Get(playerId);
            if (character && character.Inventory)
                AddInventory(result, character.Inventory.BagData, SurvivalInventoryKind.Bag);
            return result.ToArray();
        }

        // 将单个容器内的物品并入快照。
        // result（处理结果）、inventory（物品容器）、kind（类别）。
        private static void AddInventory(List<SurvivalInventorySlotSnapshot> result, InventoryData inventory,
            SurvivalInventoryKind kind)
        {
            if (inventory == null)
                return;
            // 按原槽位复制非空物品及堆叠数。
            foreach (var pair in inventory.items)
            {
                var item = pair.Value;
                if (item == null || item.quantity <= 0)
                    continue;
                result.Add(new SurvivalInventorySlotSnapshot
                {
                    Inventory = kind,
                    Slot = pair.Key,
                    ItemId = item.item_id,
                    Quantity = item.quantity,
                    Durability = item.durability,
                    ItemUid = item.uid
                });
            }
        }

        // 按容器类别和格子还原背包。
        // playerId（玩家编号）、slots（物品格集合）。
        private static void ApplyInventory(int playerId, SurvivalInventorySlotSnapshot[] slots)
        {
            var inventory = InventoryData.Get(InventoryType.Inventory, playerId); // 物品容器
            var equipment = InventoryData.GetEquip(InventoryType.Equipment, playerId); // 装备栏
            inventory.RemoveAll();
            equipment.RemoveAll();
            var incoming = slots ?? Array.Empty<SurvivalInventorySlotSnapshot>(); // 收到的状态
            // 先恢复基础容器和装备，再确定随身袋是否存在。
            foreach (var slot in incoming)
            {
                if (slot.Inventory == SurvivalInventoryKind.Bag)
                    continue;
                var target = slot.Inventory == SurvivalInventoryKind.Equipment ? equipment : inventory; // 目标容器
                target.AddItemAt(slot.ItemId, slot.Slot, slot.Quantity, slot.Durability, slot.ItemUid);
            }
            // The equipped bag determines its own inventory UID. Restore equipment before resolving it.
            var character = PlayerCharacter.Get(playerId);
            var bag = character && character.Inventory ? character.Inventory.BagData : null; // 随身袋
            // 角色可能没有随身袋，此时只恢复已存在的容器。
            if (bag == null)
                return;
            bag.RemoveAll();
            // 只向已准备好的随身袋写入对应槽位。
            foreach (var slot in incoming)
            {
                if (slot.Inventory == SurvivalInventoryKind.Bag)
                    bag.AddItemAt(slot.ItemId, slot.Slot, slot.Quantity, slot.Durability, slot.ItemUid);
            }
        }

        // 替换本地缓存的世界键值记录。
        // data（世界存档数据）、snapshot（当前生存快照）。
        private static void ReplaceWorldData(PlayerData data, SurvivalSnapshot snapshot)
        {
            data.unique_ids = (snapshot.WorldInts ?? Array.Empty<SurvivalStringIntSnapshot>())
                .Where(item => !string.IsNullOrEmpty(item.Key)).ToDictionary(item => item.Key, item => item.Value);
            data.unique_floats = (snapshot.WorldFloats ?? Array.Empty<SurvivalStringFloatSnapshot>())
                .Where(item => !string.IsNullOrEmpty(item.Key)).ToDictionary(item => item.Key, item => item.Value);
            data.unique_strings = (snapshot.WorldStrings ?? Array.Empty<SurvivalStringSnapshot>())
                .Where(item => !string.IsNullOrEmpty(item.Key)).ToDictionary(item => item.Key, item => item.Value);
            data.removed_objects = (snapshot.RemovedObjectUids ?? Array.Empty<string>())
                .Where(uid => !string.IsNullOrEmpty(uid)).Distinct().ToDictionary(uid => uid, _ => 1);
            data.hidden_objects = (snapshot.HiddenObjectUids ?? Array.Empty<string>())
                .Where(uid => !string.IsNullOrEmpty(uid)).Distinct().ToDictionary(uid => uid, _ => 1);
        }

        // 同步已经从世界移除的对象并避免重复处理。
        // removed 为已移除对象。
        private void ApplyRemovedObjects(string[] removed)
        {
            var next = new HashSet<string>(removed ?? Array.Empty<string>(), StringComparer.Ordinal);
            // 撤回新快照中已经取消的移除记录。
            foreach (var uid in _appliedRemoved)
            {
                if (!next.Contains(uid))
                    UniqueID.GetByID(uid)?.SetActive(true);
            }
            // 应用最新需要移除的场景标识。
            foreach (var uid in next)
                UniqueID.GetByID(uid)?.SetActive(false);
            _appliedRemoved.Clear();
            _appliedRemoved.UnionWith(next);
        }

        // 按稳定标识恢复场景原有对象。
        // objects 为场景对象。
        private static void ApplySceneObjects(SurvivalSceneObjectSnapshot[] objects)
        {
            // 按唯一标识还原地图中已存在的物体。
            foreach (var item in objects ?? Array.Empty<SurvivalSceneObjectSnapshot>())
            {
                var target = UniqueID.GetByID(item.Uid);
                if (target)
                    target.transform.SetPositionAndRotation(item.Position, item.Rotation);
            }
        }

        // 依据快照增删运行时掉落物。
        // items 为条目集合。
        private static void ApplyDynamicItems(SurvivalDroppedItemSnapshot[] items)
        {
            var data = PlayerData.Get(); // 世界存档数据
            var incoming = new HashSet<string>((items ?? Array.Empty<SurvivalDroppedItemSnapshot>()).Select(item => item.Uid)); // 收到的状态
            // 先清理不再存在的地面物品。
            foreach (var existing in data.dropped_items.Keys.Where(uid => !incoming.Contains(uid)).ToArray())
            {
                var sceneItem = Item.GetByUID(existing); // 场景物品
                if (sceneItem)
                    UnityEngine.Object.Destroy(sceneItem.gameObject);
                data.dropped_items.Remove(existing);
            }
            // 按唯一标识补齐或更新当前掉落物。
            foreach (var item in items ?? Array.Empty<SurvivalDroppedItemSnapshot>())
            {
                data.AddDroppedItem(item.ItemId, item.Scene, item.Position, item.Quantity, item.Durability, item.Uid);
                if (!Item.GetByUID(item.Uid))
                {
                    var spawned = Item.Spawn(item.Uid); // 已生成对象
                    if (spawned)
                        DisableObjectAuthority(spawned.gameObject);
                }
            }
        }

        // 同步对局中动态建造的物体。
        // constructions 为建造物集合。
        private static void ApplyConstructions(SurvivalConstructionSnapshot[] constructions)
        {
            var data = PlayerData.Get(); // 世界存档数据
            var incoming = new HashSet<string>((constructions ?? Array.Empty<SurvivalConstructionSnapshot>()).Select(item => item.Uid));
            // 删除权威世界中已消失的建筑。
            foreach (var existing in data.built_constructions.Keys.Where(uid => !incoming.Contains(uid)).ToArray())
            {
                var sceneObject = Construction.GetByUID(existing);
                if (sceneObject)
                    UnityEngine.Object.Destroy(sceneObject.gameObject);
                data.built_constructions.Remove(existing);
            }
            // 恢复现有建筑并补建尚未生成的对象。
            foreach (var item in constructions ?? Array.Empty<SurvivalConstructionSnapshot>())
            {
                data.built_constructions[item.Uid] = new BuiltConstructionData
                {
                    uid = item.Uid,
                    construction_id = item.DataId,
                    scene = item.Scene,
                    pos = item.Position,
                    rot = item.Rotation,
                    durability = item.Durability
                };
                if (!Construction.GetByUID(item.Uid))
                {
                    var spawned = Construction.Spawn(item.Uid); // 已生成对象
                    if (spawned)
                        DisableObjectAuthority(spawned.gameObject);
                }
            }
        }

        // 核对对象标识唯一性，避免快照写入错误目标。
        // world 为当前地图场景。
        private bool ValidateUniqueIds(Scene world)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal); // 已处理集合
            var valid = true; // 有效结果
            // 只对当前世界中的有效对象检查标识冲突。
            foreach (var uid in FindObjectsByType<UniqueID>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (uid.gameObject.scene != world || uid.GetComponentInParent<NetworkSurvivalPlayerAdapter>())
                    continue;
                // 没有稳定标识就无法在不同客户端匹配同一场景对象。
                if (string.IsNullOrWhiteSpace(uid.unique_id))
                {
                    Debug.LogError($"[Haven] Multiplayer world object has an empty UniqueID: {uid.name}", uid);
                    valid = false;
                    continue;
                }
                // 重复标识会让同步对象产生歧义，必须阻止使用这份映射。
                if (!seen.Add(uid.unique_id))
                {
                    Debug.LogError($"[Haven] Multiplayer world has duplicate UniqueID '{uid.unique_id}'.", uid);
                    valid = false;
                }
            }
            return valid;
        }

        // 客户端关闭会自行推进世界的逻辑。
        // world 为当前地图场景。
        private static void DisableClientWorldAuthority(Scene world)
        {
            // 过滤其他场景对象，停用客户端独立推进的世界逻辑。
            foreach (var behaviour in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (behaviour.gameObject.scene != world || behaviour.GetComponent<NetworkSurvivalPlayerAdapter>())
                    continue;
                if (IsWorldAuthorityBehaviour(behaviour))
                    behaviour.enabled = false;
            }
        }

        // 停用指定对象上的权威行为。
        // root 为根节点。
        private static void DisableObjectAuthority(GameObject root)
        {
            // 处理新生成对象及其子节点上的模拟组件。
            foreach (var behaviour in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (IsWorldAuthorityBehaviour(behaviour))
                    behaviour.enabled = false;
            }
        }

        // 识别只应在权威端运行的行为组件。
        // behaviour 为行为组件。
        private static bool IsWorldAuthorityBehaviour(MonoBehaviour behaviour)
        {
            return behaviour is AnimalWild || behaviour is Character || behaviour is Destructible ||
                   behaviour is Item || behaviour is Construction || behaviour is Buildable ||
                   behaviour is Plant || behaviour is Regrowth;
        }
    }
}
