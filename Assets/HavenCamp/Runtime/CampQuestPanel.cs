using System;
using System.Collections;
using System.Text;
using Haven.Framework.Bootstrap;
using Haven.Framework.CampQuests;
using Haven.Framework.Core;
using SurvivalEngine;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Haven.Camp
{
    // 管事交互面板在任务视图与聊天记录之间切换。
    public sealed class CampQuestPanel : MonoBehaviour
    {
        [SerializeField] private TMP_FontAsset font; // 字体资源
        private ICampQuestService _service; // 委托服务
        private ICampNpcChatService _chatService; // 聊天服务
        private IDisposable _subscription; // 订阅凭据
        private GameObject _dialog; // 对话框
        private TMP_Text _heading; // 标题文字
        private TMP_Text _dialogue; // 管事对白
        private TMP_Text _need; // 需求内容
        private TMP_Text _reward; // 奖励物品
        private TMP_Text _status; // 状态提示
        private TMP_Text _tracker; // 委托跟踪栏
        private TMP_Text _day; // 游戏日
        private TMP_InputField _input; // 文字输入框
        private TMP_InputField _chatInput; // 对话输入框
        private TMP_Text _chatLog; // 历史消息区
        private TMP_Text _chatStatus; // 聊天状态
        private RectTransform _chatContent; // 对话内容区
        private ScrollRect _chatScroll; // 聊天滚动视图
        private GameObject _chatPage; // 对话页
        private Button _chatSend; // 发送按钮
        private Button _chatOpen; // 对话入口
        private string _renderedChat; // 上次渲染内容
        private Image _needIcon; // 需求图标
        private Image _rewardIcon; // 奖励图标
        private Button _ask; // 询问按钮
        private Button _accept; // 接取按钮
        private Button _deliver; // 交付按钮
        private Button _abandon; // 放弃按钮
        private Button[] _preferences; // 可选偏好
        private string _preference = "urgent"; // 玩家偏好
        private string _session; // 当前会话
        private bool _ownsPause; // 本面板是否发起暂停
        private float _nextRefresh; // 下次刷新时刻
        private readonly Color _ink = new Color(0.91f, 0.91f, 0.82f); // 深色文字色
        private readonly Color _gold = new Color(0.78f, 0.61f, 0.32f); // 金色强调色

        public bool IsOpen => _dialog && _dialog.activeSelf; // 面板是否打开
        public bool IsChatOpen => IsOpen && _chatPage && _chatPage.activeSelf; // 是否处于对话页
        // 关联面板使用的角色及交互对象。
        // value 为面板字体。
        public void Configure(TMP_FontAsset value) { font = value; }

        // 准备界面和初始显示状态。
        private void Awake() { CreateUi(); }

        // 检查输入和交互条件，避免离开后继续操作。
        private void Update()
        {
            // 面板可能先于热更模块就绪，后续帧继续尝试获取服务。
            if (_service == null)
            {
                var context = GameBootstrap.Instance?.Context;
                if (context != null && context.Services.TryResolve<ICampQuestService>(out _service))
                    _subscription = context.Events.Subscribe<CampQuestChanged>(change => _status.text = change.Message);
            }
            if (_chatService == null)
                GameBootstrap.Instance?.Context?.Services.TryResolve<ICampNpcChatService>(out _chatService);
            if (Time.unscaledTime < _nextRefresh) return;
            _nextRefresh = Time.unscaledTime + 0.2f;
            Refresh();
        }

        // 进入交互状态并展示当前委托。
        public void Open()
        {
            if (IsOpen) return;
            _dialog.SetActive(true);
            _chatPage.SetActive(false);
            var game = TheGame.Get();
            _ownsPause = game && !game.IsPausedByScript();
            if (_ownsPause) game.PauseScripts();
            _session = _service?.GetView().World?.sessionId;
            _status.text = "物资交付后计入营地储备，不会自动建造或添加燃料。";
            Refresh();
        }

        // 收起面板并结束本轮交互。
        public void Close()
        {
            if (_dialog) _dialog.SetActive(false);
            if (_ownsPause && TheGame.Get()) TheGame.Get().UnpauseScripts();
            _ownsPause = false;
            if (_input) _input.DeactivateInputField();
            if (_chatInput) _chatInput.DeactivateInputField();
        }

        // 依据最新任务、物资和完成次数更新按钮与文案。
        private void Refresh()
        {
            if (_service == null)
            {
                _tracker.text = "营地物资委托\n正在准备任务系统…";
                _ask.interactable = false;
                return;
            }
            var view = _service.GetView();
            if (view.World == null) { if (IsOpen) Close(); return; }
            if (IsOpen && (!view.World.alive || view.World.distance > 3.2f || (_session != null && _session != view.World.sessionId))) Close();
            var record = view.Active ?? view.Offer; // 委托记录
            _day.text = $"HAVEN   /   第 {view.World.day} 天   {Mathf.FloorToInt(view.World.hour):00}:00";
            _heading.text = record?.definition.title ?? "营地物资委托";
            _dialogue.text = record?.dialogue ?? "荒野中的日子需要互相照应。告诉我你今天想做些什么，我来看看营地还缺哪些储备。";
            if (view.Busy) _dialogue.text = "管事正在查看营地储备…\n你可以关闭面板，稍后再来查看。";
            var definition = record?.definition; // 委托定义
            var held = definition == null ? 0 : definition.itemId == "wood" ? view.World.wood : view.World.rock; // 已持有的任务物资数
            _need.text = definition == null ? "交付物资\n木材 / 石料" : $"交付{ItemName(definition.itemId)} ×{definition.quantity}\n随身持有 {held}";
            _reward.text = definition == null ? "营地回礼\n新鲜面包" : $"面包 ×{definition.rewardQuantity}\n交付时一次结算";
            _needIcon.sprite = ItemData.Get(definition?.itemId ?? "wood")?.icon;
            _rewardIcon.sprite = ItemData.Get("bread")?.icon;
            _tracker.text = view.Active == null
                ? $"营地物资委托\n点击出生点附近的营地管事\n今日完成 {view.CompletedToday}/2"
                : $"{view.Active.definition.title}\n{ItemName(view.Active.definition.itemId)} {view.Held}/{view.Active.definition.quantity}  ·  返回管事处交付\n今日完成 {view.CompletedToday}/2";
            _ask.gameObject.SetActive(record == null);
            _accept.gameObject.SetActive(view.Offer != null && view.Active == null);
            _deliver.gameObject.SetActive(view.Active != null);
            _abandon.gameObject.SetActive(record != null);
            var available = !view.Busy && string.IsNullOrEmpty(view.Error) && view.World.alive;
            _ask.interactable = available && view.CompletedToday < 2;
            _accept.interactable = available;
            _deliver.interactable = available && definition != null && held >= definition.quantity;
            _abandon.interactable = available;
            _input.interactable = available && record == null;
            _chatOpen.interactable = _chatService != null && view.World.alive;
            _chatSend.interactable = _chatService != null && !_chatService.Busy;
            _chatInput.interactable = _chatService != null && !_chatService.Busy;
            // 统一更新各偏好选项的可操作状态。
            foreach (var button in _preferences) button.interactable = available && record == null;
            if (IsChatOpen) RenderChat();
            if (!string.IsNullOrEmpty(view.Error)) _status.text = view.Error;
            else if (view.CompletedToday >= 2 && record == null) _status.text = "今天的两项委托已经完成。谢谢你的帮助，明天再来吧。";
        }

        // 请求符合当前偏好的候选委托。
        private void Ask()
        {
            if (_service != null) StartCoroutine(SafeCoroutine.Run(_service.Propose(_preference, _input.text, ShowResult),
                exception => _status.text = "本次询问未完成，请关闭面板后再试。"));
        }

        // 将操作结果反馈给玩家并刷新界面。
        // result 为处理结果。
        private void ShowResult(FrameworkResult result)
        {
            if (!result.Succeeded) _status.text = result.Error.Message;
            Refresh();
        }

        // 记住玩家选择的委托偏好。
        // value 为选中的偏好。
        private void SelectPreference(string value)
        {
            _preference = value;
            var values = new[] { "easy", "urgent", "more" }; // 候选值
            // 逐个区分当前选项和其他偏好。
            for (var index = 0; index < _preferences.Length; index++)
                _preferences[index].GetComponent<Image>().color = values[index] == value ? new Color(0.34f, 0.40f, 0.24f) : new Color(0.19f, 0.23f, 0.18f);
        }

        // 切换到对话页并恢复历史消息。
        public void OpenChat()
        {
            if (!IsOpen || _chatService == null) return;
            _chatPage.SetActive(true);
            _chatStatus.text = "只聊营地与当前处境；聊天不会直接改变背包或委托。";
            RenderChat();
        }

        // 返回委托页，重新核对当前任务状态。
        public void ShowQuests()
        {
            if (!_chatPage) return;
            _chatInput.DeactivateInputField();
            _chatPage.SetActive(false);
            Refresh();
        }

        // 提交输入并在答复到达后刷新对话。
        private void SendChat()
        {
            if (_chatService == null || _chatService.Busy || string.IsNullOrWhiteSpace(_chatInput.text)) return;
            var message = _chatInput.text; // 消息内容
            _chatStatus.text = "管事正在想…";
            StartCoroutine(SafeCoroutine.Run(_chatService.Send(message, result =>
            {
                // 只把成功回复加入正常展示流程，失败则反馈当前状态。
                if (result.Succeeded)
                {
                    _chatInput.text = string.Empty;
                    _chatStatus.text = result.Value.source == "deepseek" ? "在线回复" : "本地回复（当前无法连接 AI）";
                    RenderChat();
                }
                else _chatStatus.text = result.Error.Message;
            }), exception => _chatStatus.text = "交谈未完成，请稍后再试。"));
        }

        // 按轮次显示对话和回复来源。
        private void RenderChat()
        {
            if (_chatService == null) return;
            var history = _chatService.GetHistory(); // 对话历史
            var transcript = new StringBuilder(); // 对话全文
            if (history.Length == 0) transcript.Append("管事：营地里有什么想问的？我知道眼下的物资和委托。\n");
            // 按历史顺序显示玩家提问与管事回答。
            foreach (var turn in history)
            {
                transcript.Append(turn.role == "player" ? "你：" : "管事：");
                transcript.Append(turn.text).Append("\n\n");
            }
            var rendered = transcript.ToString(); // 已显示内容
            if (rendered == _renderedChat) return;
            _renderedChat = rendered;
            _chatLog.text = rendered;
            _chatLog.ForceMeshUpdate();
            var height = Mathf.Max(326, _chatLog.preferredHeight + 22); // 高度
            _chatContent.sizeDelta = new Vector2(0, height);
            _chatLog.rectTransform.sizeDelta = new Vector2(610, height - 16);
            Canvas.ForceUpdateCanvases();
            _chatScroll.verticalNormalizedPosition = 0;
        }

        // 生成任务区、聊天区与操作控件。
        private void CreateUi()
        {
            var canvas = gameObject.AddComponent<Canvas>(); // 画布
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 250;
            var scaler = gameObject.AddComponent<CanvasScaler>(); // 画布缩放器
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
            scaler.matchWidthOrHeight = 0.5f;
            gameObject.AddComponent<GraphicRaycaster>();

            var tracker = Box(transform, "Quest tracker", new Vector2(330, 122), new Color(0.055f, 0.08f, 0.06f, 0.91f)); // 委托跟踪栏
            tracker.anchorMin = tracker.anchorMax = new Vector2(1, 1);
            tracker.pivot = new Vector2(1, 1);
            tracker.anchoredPosition = new Vector2(-20, -20);
            tracker.GetComponent<Image>().raycastTarget = false;
            _tracker = Label(tracker, "Tracker text", 20, 15, 290, 96, 18, _ink);

            var overlay = Box(transform, "Camp modal input shield", Vector2.zero, new Color(0, 0, 0, 0.30f)); // 遮罩层
            overlay.anchorMin = Vector2.zero;
            overlay.anchorMax = Vector2.one;
            overlay.offsetMin = overlay.offsetMax = Vector2.zero;
            _dialog = overlay.gameObject;
            var dialog = Box(overlay, "Camp quest panel", new Vector2(720, 590), new Color(0.075f, 0.10f, 0.075f, 0.99f)); // 对话框
            dialog.anchorMin = dialog.anchorMax = new Vector2(0.5f, 0.5f);
            dialog.pivot = new Vector2(0.5f, 0.5f);
            dialog.anchoredPosition = Vector2.zero;
            _day = Label(dialog, "Day", 30, 20, 590, 25, 15, _gold);
            Label(dialog, "Steward", 30, 55, 580, 44, 30, _ink).text = "营地管事";
            _chatOpen = MakeButton(dialog, "聊聊营地", 475, 23, 139, 34, OpenChat);
            MakeButton(dialog, "关闭", 626, 23, 70, 34, Close);
            _heading = Label(dialog, "Quest title", 30, 108, 650, 32, 23, _gold);
            _dialogue = Label(dialog, "Dialogue", 30, 148, 650, 87, 20, _ink);
            _dialogue.enableWordWrapping = true;

            var materials = Box(dialog, "Material card", new Vector2(320, 78), new Color(0.13f, 0.17f, 0.13f)); // 所需材料
            Place(materials, 30, 243, 320, 78);
            _needIcon = Icon(materials, "Material icon", 14, 12);
            _need = Label(materials, "Material detail", 78, 12, 232, 62, 18, _ink);
            var rewards = Box(dialog, "Reward card", new Vector2(320, 78), new Color(0.13f, 0.17f, 0.13f)); // 奖励集合
            Place(rewards, 366, 243, 320, 78);
            _rewardIcon = Icon(rewards, "Reward icon", 14, 12);
            _reward = Label(rewards, "Reward detail", 78, 12, 232, 62, 18, _ink);

            _preferences = new[]
            {
                MakeButton(dialog, "轻松一些", 30, 337, 204, 37, () => SelectPreference("easy")),
                MakeButton(dialog, "营地最急需", 247, 337, 220, 37, () => SelectPreference("urgent")),
                MakeButton(dialog, "多搬一点", 480, 337, 206, 37, () => SelectPreference("more"))
            };
            SelectPreference("urgent");
            var inputRect = Box(dialog, "Preference input", new Vector2(656, 43), new Color(0.04f, 0.065f, 0.045f)); // 输入框矩形
            Place(inputRect, 30, 389, 656, 43);
            _input = inputRect.gameObject.AddComponent<TMP_InputField>();
            var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D)).GetComponent<RectTransform>(); // 可见区域
            viewport.SetParent(inputRect, false);
            Place(viewport, 12, 5, 632, 33);
            var inputText = Label(viewport, "Input text", 0, 0, 632, 33, 18, _ink); // 输入文本
            var placeholder = Label(viewport, "Placeholder", 0, 0, 632, 33, 18, new Color(0.5f, 0.57f, 0.47f)); // 输入提示
            placeholder.text = "可选：例如“今天我想采些石头”（最多 120 字）";
            _input.textViewport = viewport;
            _input.textComponent = inputText;
            _input.placeholder = placeholder;
            _input.characterLimit = 120;
            _input.lineType = TMP_InputField.LineType.SingleLine;
            _input.caretColor = _ink;
            _input.customCaretColor = true;
            _status = Label(dialog, "Status", 30, 444, 656, 56, 16, new Color(0.70f, 0.76f, 0.65f));
            _ask = MakeButton(dialog, "询问营地需求", 30, 517, 320, 44, Ask);
            _accept = MakeButton(dialog, "接受这项委托", 30, 517, 320, 44, () => ShowResult(_service.Accept()));
            _deliver = MakeButton(dialog, "交付物资并领取口粮", 30, 517, 320, 44, () => ShowResult(_service.Deliver()));
            _abandon = MakeButton(dialog, "放弃 / 换一项", 366, 517, 320, 44, () => ShowResult(_service.Abandon()));
            _accept.gameObject.SetActive(false);
            _deliver.gameObject.SetActive(false);
            _abandon.gameObject.SetActive(false);

            var chat = Box(dialog, "Camp chat page", new Vector2(720, 590), new Color(0.075f, 0.10f, 0.075f, 1)); // 聊天区域
            Place(chat, 0, 0, 720, 590);
            _chatPage = chat.gameObject;
            Label(chat, "Chat heading", 30, 23, 430, 36, 28, _ink).text = "与营地管事交谈";
            MakeButton(chat, "询问委托", 475, 23, 139, 34, ShowQuests);
            MakeButton(chat, "关闭", 626, 23, 70, 34, Close);
            Label(chat, "Chat note", 30, 68, 650, 27, 15, _gold).text = "管事只提供建议；物资与任务仍由游戏规则结算。";
            var scrollBox = Box(chat, "Chat transcript", new Vector2(656, 330), new Color(0.045f, 0.07f, 0.05f)); // 滚动容器
            Place(scrollBox, 30, 104, 656, 330);
            _chatScroll = scrollBox.gameObject.AddComponent<ScrollRect>();
            _chatScroll.horizontal = false;
            _chatScroll.vertical = true;
            _chatScroll.movementType = ScrollRect.MovementType.Clamped;
            var scrollViewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(Mask)).GetComponent<RectTransform>();
            scrollViewport.SetParent(scrollBox, false);
            Place(scrollViewport, 8, 7, 640, 316);
            scrollViewport.GetComponent<Image>().color = new Color(1, 1, 1, 0.01f);
            scrollViewport.GetComponent<Mask>().showMaskGraphic = false;
            _chatContent = new GameObject("Content", typeof(RectTransform)).GetComponent<RectTransform>();
            _chatContent.SetParent(scrollViewport, false);
            _chatContent.anchorMin = new Vector2(0, 1);
            _chatContent.anchorMax = new Vector2(1, 1);
            _chatContent.pivot = new Vector2(0, 1);
            _chatContent.anchoredPosition = Vector2.zero;
            _chatContent.sizeDelta = new Vector2(0, 326);
            _chatLog = Label(_chatContent, "Chat text", 12, 8, 610, 310, 18, _ink);
            _chatLog.enableWordWrapping = true;
            _chatScroll.viewport = scrollViewport;
            _chatScroll.content = _chatContent;
            var chatInputBox = Box(chat, "Chat input", new Vector2(518, 44), new Color(0.04f, 0.065f, 0.045f)); // 对话输入区域
            Place(chatInputBox, 30, 449, 518, 44);
            _chatInput = chatInputBox.gameObject.AddComponent<TMP_InputField>();
            var chatInputViewport = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D)).GetComponent<RectTransform>();
            chatInputViewport.SetParent(chatInputBox, false);
            Place(chatInputViewport, 12, 5, 494, 34);
            var chatInputText = Label(chatInputViewport, "Input text", 0, 0, 494, 34, 18, _ink); // 对话输入文字
            var chatPlaceholder = Label(chatInputViewport, "Placeholder", 0, 0, 494, 34, 18, new Color(0.5f, 0.57f, 0.47f)); // 对话占位文字
            chatPlaceholder.text = "问问营地、夜晚、眼下的委托…（120 字内）";
            _chatInput.textViewport = chatInputViewport;
            _chatInput.textComponent = chatInputText;
            _chatInput.placeholder = chatPlaceholder;
            _chatInput.characterLimit = 120;
            _chatInput.lineType = TMP_InputField.LineType.SingleLine;
            _chatInput.caretColor = _ink;
            _chatInput.customCaretColor = true;
            _chatSend = MakeButton(chat, "发送", 560, 449, 126, 44, SendChat);
            _chatStatus = Label(chat, "Chat status", 30, 505, 650, 52, 16, new Color(0.70f, 0.76f, 0.65f));
            _chatPage.SetActive(false);
            _dialog.SetActive(false);
        }

        // 创建界面的背景区域。
        // parent（父节点）、name（界面节点名称）、size（大小）、color（控件颜色）。
        private RectTransform Box(Transform parent, string name, Vector2 size, Color color)
        {
            var rect = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>(); // 布局矩形
            rect.SetParent(parent, false);
            rect.sizeDelta = size;
            rect.GetComponent<Image>().color = color;
            return rect;
        }

        // 创建可显示中文的文字控件。
        // parent（父节点）、name（界面节点名称）、x（横向坐标）、y（纵向坐标）、w（宽度）、h（高度）、size（字号）。
        // color（控件颜色）。
        private TMP_Text Label(Transform parent, string name, float x, float y, float w, float h, float size, Color color)
        {
            var label = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>(); // 显示标签
            label.transform.SetParent(parent, false);
            Place(label.rectTransform, x, y, w, h);
            label.font = font;
            label.fontSize = size;
            label.color = color;
            label.richText = false;
            label.raycastTarget = false;
            label.text = string.Empty;
            return label;
        }

        // 创建按钮并绑定对应操作。
        // parent（父节点）、title（标题）、x（横向坐标）、y（纵向坐标）、w（宽度）、h（高度）、clicked（点击回调）。
        private Button MakeButton(Transform parent, string title, float x, float y, float w, float h, UnityEngine.Events.UnityAction clicked)
        {
            var rect = Box(parent, title, new Vector2(w, h), new Color(0.27f, 0.34f, 0.23f)); // 布局矩形
            Place(rect, x, y, w, h);
            var button = rect.gameObject.AddComponent<Button>(); // 交互按钮
            button.onClick.AddListener(clicked);
            var text = Label(rect, "Text", 0, 0, w, h, 18, _ink); // 文本内容
            text.text = title;
            text.alignment = TextAlignmentOptions.Center;
            return button;
        }

        // 在任务区域放置物品图标。
        // parent（父节点）、name（界面节点名称）、x（横向坐标）、y（纵向坐标）。
        private Image Icon(Transform parent, string name, float x, float y)
        {
            var rect = Box(parent, name, new Vector2(52, 52), Color.white); // 布局矩形
            Place(rect, x, y, 52, 52);
            rect.GetComponent<Image>().preserveAspect = true;
            return rect.GetComponent<Image>();
        }

        // 用锚点和偏移确定控件所占区域。
        // rect（布局矩形）、x（横向坐标）、y（纵向坐标）、w（宽度）、h（高度）。
        private static void Place(RectTransform rect, float x, float y, float w, float h)
        {
            rect.anchorMin = rect.anchorMax = new Vector2(0, 1);
            rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(w, h);
        }

        // 将物品标识转换为面板可读名称。
        // id 为唯一标识。
        private static string ItemName(string id) => id == "wood" ? "木材" : "石料";
        // 清理面板持有的订阅和资源。
        private void OnDestroy() { Close(); _subscription?.Dispose(); }
    }
}
