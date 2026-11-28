using UnityEngine;
using UnityEngine.InputSystem;

namespace ThreeC.Player
{
    /// <summary>在首个场景加载前创建，跨场景接收本地玩家输入。</summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("")]
    public sealed class PlayerInputSystem : MonoBehaviour
    {
        private static PlayerInputSystem instance;
        private static ulong nextDashPressId;
        private InputActionAsset actions;
        private InputAction move;
        private InputAction walk;
        private InputAction sprint;
        private InputAction guard;
        private InputAction dash;
        private InputAction lightAttack;
        private InputAction heavyAttack;
        private InputAction skill;
        private ulong latestDashPressId;

        public static ulong LatestDashPressId => instance != null ? instance.latestDashPressId : 0;
        internal static event System.Action<AttackButton, double> AttackPressed;
        internal static event System.Action<ulong, double> DashPressed;

        // 清理输入实例和边沿订阅，支持关闭域重载时重新进入游戏。
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            instance = null;
            nextDashPressId = 0;
            AttackPressed = null;
            DashPressed = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void CreateInstance()
        {
            if (instance == null)
                new GameObject("玩家输入系统").AddComponent<PlayerInputSystem>();
        }

        // 为当前输入实例绑定所有按键边沿，并统一启用动作资产。
        private void OnEnable()
        {
            if (instance != null && instance != this)
            {
                Destroy(this);
                return;
            }

            instance = this;
            DontDestroyOnLoad(gameObject);
            if (!actions && !BindActions())
            {
                enabled = false;
                return;
            }
            dash.performed += RecordDashPress;
            lightAttack.performed += RecordAttackPress;
            heavyAttack.performed += RecordAttackPress;
            skill.performed += RecordAttackPress;
            actions.Enable();
        }

        // 从同一份资源解析移动和战斗动作，完整绑定后才发布可用实例。
        private bool BindActions()
        {
            var source = Resources.Load<InputActionAsset>("GameInput");
            if (!source)
            {
                Debug.LogError("缺少玩家输入资源 GameInput。", this);
                return false;
            }
            var copy = Instantiate(source);
            try
            {
                var player = copy.FindActionMap("Player") ?? throw new System.ArgumentException("缺少 Player 动作图。");
                move = player.FindAction("Move", true);
                walk = player.FindAction("Walk", true);
                sprint = player.FindAction("Sprint", true);
                guard = player.FindAction("Guard", true);
                dash = player.FindAction("Dash", true);
                var combat = copy.FindActionMap("Combat") ?? throw new System.ArgumentException("缺少 Combat 动作图。");
                lightAttack = combat.FindAction("LightAttack", true);
                heavyAttack = combat.FindAction("HeavyAttack", true);
                skill = combat.FindAction("Skill", true);
                actions = copy;
                return true;
            }
            catch (System.ArgumentException error)
            {
                Debug.LogError($"玩家输入资源 GameInput 的动作配置无效：{error.Message}", this);
                Destroy(copy);
                return false;
            }
        }

        // 注销边沿再统一停用动作，清除上次冲刺编号。
        private void OnDisable()
        {
            if (!actions) return;
            dash.performed -= RecordDashPress;
            lightAttack.performed -= RecordAttackPress;
            heavyAttack.performed -= RecordAttackPress;
            skill.performed -= RecordAttackPress;
            actions.Disable();
            latestDashPressId = 0;
        }

        // 销毁该实例独占的动作副本，并释放单例。
        private void OnDestroy()
        {
            if (instance == this) instance = null;
            if (actions) Destroy(actions);
        }

        // 先更新可轮询的冲刺编号，再通知依赖输入边沿的订阅者。
        private void RecordDashPress(InputAction.CallbackContext context)
        {
            latestDashPressId = ++nextDashPressId;
            DashPressed?.Invoke(latestDashPressId, context.time);
        }
        // 发布按键种类及与 realtimeSinceStartup 同源的设备时刻。
        private void RecordAttackPress(InputAction.CallbackContext context)
        {
            AttackPressed?.Invoke(context.action == skill ? AttackButton.Skill :
                context.action == lightAttack ? AttackButton.Light : AttackButton.Heavy, context.time);
        }

        /// <summary>读取当前动作值。短突进编号可重复读取，每个使用方自行记录已处理的编号。</summary>
        public static PlayerInputSample Read()
        {
            if (instance == null || !instance.isActiveAndEnabled)
                return default;

            return new PlayerInputSample(instance.move.ReadValue<Vector2>(), instance.walk.IsPressed(),
                instance.sprint.IsPressed(), instance.guard.IsPressed(), instance.latestDashPressId);
        }
    }

    public enum AttackButton
    {
        [InspectorName("无")] None,
        [InspectorName("轻击")] Light,
        [InspectorName("重击")] Heavy,
        [InspectorName("技能（E）")] Skill
    }

    /// <summary>按到达顺序保存按下边沿。普通单击不分配数组，快照可以安全交给预测线程。</summary>
    public readonly struct AttackButtonPresses
    {
        public AttackButton First { get; }
        private readonly AttackButton[] following;
        public int Count => First == AttackButton.None ? 0 : 1 + (following?.Length ?? 0);
        public AttackButton Second => Count > 1 ? following[0] : AttackButton.None;
        public AttackButton this[int index] => index == 0 ? First : following[index - 1];

        private AttackButtonPresses(AttackButton first, AttackButton[] following)
        {
            First = first;
            this.following = following;
        }

        // 检查枚举是否对应一个具体的攻击按键。
        internal static bool IsValid(AttackButton button) =>
            button == AttackButton.Light || button == AttackButton.Heavy || button == AttackButton.Skill;

        // 将有效攻击按键追加到新快照并保留原有顺序。
        public AttackButtonPresses With(AttackButton button)
        {
            if (!IsValid(button)) return this;
            if (First == AttackButton.None) return new AttackButtonPresses(button, null);
            var next = new AttackButton[Count];
            following?.CopyTo(next, 0);
            next[next.Length - 1] = button;
            return new AttackButtonPresses(First, next);
        }
    }

    /// <summary>玩家的原始操作，移动保留摇杆幅值，方向尚未按相机转换。</summary>
    public readonly struct PlayerInputSample
    {
        public Vector2 Move { get; }
        public bool WalkHeld { get; }
        public bool SprintHeld { get; }
        public bool GuardHeld { get; }
        public ulong DashPressId { get; } // 最近一次短突进按下的编号，零表示没有请求。

        internal PlayerInputSample(Vector2 move, bool walkHeld, bool sprintHeld, bool guardHeld, ulong dashPressId)
        {
            Move = move;
            WalkHeld = walkHeld;
            SprintHeld = sprintHeld;
            GuardHeld = guardHeld;
            DashPressId = dashPressId;
        }
    }
}
