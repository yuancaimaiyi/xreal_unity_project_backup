# XREAL Unity VPS — super 模式接入 (2026-12-11)

## 背景

服务端 /vps/single 和 /vps/stereo 都新增了 `mode` 字段 (`normal` | `super`)：

- `normal` (默认): LightGlue matcher, 低延迟, 日常热启动用
- `super` : FlexGlue matcher + descriptor 现算, 高精度, 低纹理 / 重复结构 / 冷启动用；
  服务端检索数会减半以抵消耗时

**策略共识**: 初始定位 / 冷启动恒走 super ——
Posidon 多帧融合对首帧没有反向校验, 初始定位精度决定后面所有帧的基准。
热启动有 Posidon 兜底可以走 normal 省延迟; 需要时可用开关强制 super。

## 文件改动 (5 个, 和 2026-11-02 stereo 同一套位置)

替换方式: 把本文件夹里的 5 个 .cs 整体覆盖到 Unity 工程下面的对应路径即可, 无需新增文件、无需改 asmdef / scene / prefab。

| 本文件夹文件 | Unity 工程里的目标路径 |
|---|---|
| `AppEnum.cs` | `Assets/Scripts/AppLogic/Core/AppEnum.cs` |
| `LocalizeUtility.cs` | `Assets/Scripts/Utility/LocalizeUtility.cs` |
| `StereoLocalizeTypes.cs` | `Assets/Scripts/Utility/StereoLocalizeTypes.cs` |
| `HttpRequestManager.cs` | `Assets/Scripts/Manager/HttpRequestManager.cs` |
| `LocalizeMediator.cs` | `Assets/Scripts/AppLogic/Module/Localize/LocalizeMediator.cs` |

具体改了什么:

1. `AppEnum.cs` — 新增事件常量 `SWITCH_SUPER_MODE = "switch_super_mode"`
2. `LocalizeUtility.cs` — `VPSRequestInfo` 加 `public string mode = "normal";`
3. `StereoLocalizeTypes.cs` — `StereoVPSRequestInfo` 加 `public string mode = "normal";`
4. `HttpRequestManager.cs` — 两条 JSON payload (`SendVPSRequestCoroutine` / `SendStereoVPSRequestCoroutine`) 都加 `mode` 字段
5. `LocalizeMediator.cs`
   - 新增 Inspector 开关 `[SerializeField] private bool m_UseSuper = false;` —— 热启动是否强制 super
   - 新增 Inspector 开关 `[SerializeField] private bool m_ForceNormalOnColdStart = false;` —— 冷启动降级逃生口
   - 注册 `switch_super_mode` 和 `switch_force_normal_on_cold_start` 两个事件
   - 新增 `HandleSwitchSuperMode()` / `HandleSwitchForceNormalOnColdStart()` / `ResolveVpsMode()` 三个方法
   - 单目 / 双目两条请求构造处都填 `mode = ResolveVpsMode()`
   - `[VPS返回]` 日志加上 super/normal 标签

### 决策逻辑

```
if (!m_IsLocalized)   return m_ForceNormalOnColdStart ? "normal" : "super";   // 冷启动, 默认 super
else                  return m_UseSuper              ? "super"  : "normal";   // 热启动, 默认 normal
```

默认两个开关都不勾 = 冷启动 super + 热启动 normal —— 推荐配置。

## 开关方式

### 方式 A：Inspector 勾选
挂有 `LocalizeMediator` 的 GameObject → Inspector:
- `Use Super` —— 勾上 = 热启动也强制 super
- `Force Normal On Cold Start` —— 勾上 = 冷启动降级为 normal (逃生口, 生产不要动)

### 方式 B：运行时动态切换
```csharp
// 热启动是否强制 super
AppFacade.GetInstance().dispatchEvent("switch_super_mode", "1");  // 开
AppFacade.GetInstance().dispatchEvent("switch_super_mode", "0");  // 关 (默认)

// 冷启动降级逃生口 (super 吞吐爆了 / 弱网 / 调试才用)
AppFacade.GetInstance().dispatchEvent("switch_force_normal_on_cold_start", "1");  // 冷启动改走 normal
AppFacade.GetInstance().dispatchEvent("switch_force_normal_on_cold_start", "0");  // 恢复冷启动 super (默认)
```

## 和 stereo 开关互不影响

- `m_UseStereo` / `switch_stereo_mode` 决定走 /vps/single 还是 /vps/stereo
- `m_UseSuper`  / `switch_super_mode`  决定 payload 里 `mode` 字段值

四种组合都支持。推荐 AR 眼镜配置：
- `m_UseStereo = true`, `m_UseSuper = false` → 冷启动 stereo+super, 热启动 stereo+normal

## Score 阈值 (未改动, 仅说明)

`LocalizeMediator.HandleGetVPSResponse`:
```csharp
float scoreGate = m_IsLocalized ? 0.75f : (m_UseStereo ? 0.75f : 0.80f);
```

| 阶段 | 单目 | 双目 |
|---|---|---|
| 冷启动 (`!m_IsLocalized`) | **0.80** | **0.75** |
| 热启动 (`m_IsLocalized`)  | 0.75 | 0.75 |

- 冷启动单目最严 (0.80): Posidon 无反向校验 + 单源 FOV 窄, 边缘错锁风险高
- 冷启动双目松一档 (0.75): 基线 + 左右 FOV 互补, 置信度天然更高
- 热启动统一 0.75: Posidon 兜底过滤外点, 优先保成功率

super/normal 不影响阈值 —— 服务端 2026-11 封版后四条通路 (gravity-single / gravity-stereo / standard-single / generalized-stereo) 都输出同款 4 因子 confidence, 阈值物理意义一致。

## 兼容性

- `mode` 字段默认 `"normal"`, 旧客户端 / 不携带该字段的请求服务端也接受
- `HttpRequestManager` 做了 `string.IsNullOrEmpty` 兜底, info.mode 为空时发 "normal"
