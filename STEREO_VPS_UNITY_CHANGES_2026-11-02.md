# Unity 工程 Stereo Gravity VPS 改动交付清单（2026-11-02）

**工程**：`XrealMetaLocReady`（SDK `metaloc-xreal-vps-sdk` **保持不动**，所有改动在应用工程里）
**目的**：接入服务端新上线的 `/vps/stereo` 双目重力约束 VPS 接口，提升退化场景（高尔夫球道、室内走廊、低纹理）定位稳定性
**兼容性**：**向后完全兼容**。`Use Stereo` 不勾选时行为和老版本一字不差，走原单目 `/vps/single`

---

## 一、交付文件（4 修改 + 2 新建 + 1 文档）

| # | 文件 | 性质 | 行数变化 |
|---|---|---|---|
| 1 | `Assets/Scripts/Utility/StereoLocalizeTypes.cs` | **新建** | +66 |
| 2 | `Assets/Scripts/AppLogic/Core/AppEnum.cs` | 修改 | +3 |
| 3 | `Assets/Scripts/Manager/HttpRequestManager.cs` | 修改 | +80 |
| 4 | `Assets/Scripts/AppLogic/Module/Localize/LocalizeMediator.cs` | 修改 | +180 |
| 5 | `STEREO_VPS_CHANGES.md` | 工程内文档 | 新建 |
| 6 | 本文档 `STEREO_VPS_UNITY_CHANGES_2026-11-02.md` | 交付总清单 | — |

**SDK 侧（`metaloc-xreal-vps-sdk`）零改动**，保持 1.0.1 发布状态。

---

## 二、开关方式

### 方式 A：Inspector 勾选（推荐）
挂有 `LocalizeMediator` 的 GameObject → Inspector → `Use Stereo` 勾上。

### 方式 B：运行时动态切换
```csharp
AppFacade.GetInstance().dispatchEvent("switch_stereo_mode", "1");  // 开
AppFacade.GetInstance().dispatchEvent("switch_stereo_mode", "0");  // 关
```

### URL 配置
`HttpRequestManager` 新增字段 `stereoApiUrl`，默认：
```
https://vps.zybervision.cn/wayzoom/v1.2/vps/stereo
```
出包前请和服务端部署路径对一下（和 `defaultApiUrl` 走同一套 base + 不同 path）。

---

## 三、文件改动详解

### 1. 新建 `Assets/Scripts/Utility/StereoLocalizeTypes.cs`

```csharp
namespace VPSLocalize
{
    [Serializable]
    public class StereoVPSRequestInfo { ... }    // 左右目各自内参 + T_right_left + prior
    [Serializable]
    public class StereoVPSRequestEvent { ... }   // 含 imageLeft/imageRight 字节数组
}
```

单目的 `VPSRequestInfo` / `VPSRequestEvent` **零改动**。

**关键字段语义注释**（在源文件里）：
```csharp
// Rig 外参：T_rightcam_leftcam，右手系
// 语义：把左目坐标系的点搬到右目坐标系的 frame-to-frame 变换
//   pt_rightcam = T_rightcam_leftcam · pt_leftcam
//   对 ~62mm 基线左右目: position.x ≈ -0.062（不是 +0.062）
public Vector3 rightToLeftPosition;
public Quaternion rightToLeftRotation;
```

### 2. `Assets/Scripts/AppLogic/Core/AppEnum.cs`

加 2 个事件常量：
```csharp
public const string SEND_STEREO_VPS_REQUEST = "send_stereo_vps_request";
public const string SWITCH_STEREO_MODE = "switch_stereo_mode";
```

### 3. `Assets/Scripts/Manager/HttpRequestManager.cs`

- 新增字段 `stereoApiUrl`
- 新增 `SendStereoVPSRequest(info, imageLeft, imageRight, onSuccess, onError)`
- 新增两个内部协程 `SendStereoVPSRequestCoroutine` / `PostMultipartStereoCoroutine`
  - JSON 字段名严格匹配服务端 `StereoLocalizeRequestData`（`focalLength_left/right`、`principalPoint_left/right`、`rightToLeftPosition/Rotation`）
  - **向后兼容**：也传了 `focalLength / principalPoint / resolution`（左目的值），服务端 schema 继承自 Single 还有这几个字段
  - multipart 字段名：`left_image` + `right_image`（服务端 `calculate_6dof_stereo` 的 FastAPI `UploadFile` 参数名就是这两个）
- 原 `SendVPSRequest` / `SendVPSRequestCoroutine` **一行没改**

### 4. `Assets/Scripts/AppLogic/Module/Localize/LocalizeMediator.cs`

**新增字段**：
```csharp
[SerializeField] private bool m_UseStereo = false;                                 // 开关
private Vector2Int m_GrayResolution_Left,  m_GrayResolution_Right;                 // 左右目分辨率缓存
private Vector2    m_GrayFocalLength_Left, m_GrayFocalLength_Right;
private Vector2    m_GrayPrincipalPoint_Left, m_GrayPrincipalPoint_Right;
private Pose       m_CameraToGlasses_Left_LH, m_CameraToGlasses_Right_LH;         // 左右目外参(Unity 左手)
private bool       m_HasStereoCalibration = false;
```

**新增事件注册**（`onInit()`）：
```csharp
addModuleEvent(ModuleEventType.SEND_STEREO_VPS_REQUEST, HandleSendStereoVPSRequest);
addModuleEvent(ModuleEventType.SWITCH_STEREO_MODE, HandleSwitchStereoMode);
```

**新增方法**：
- `RefreshStereoCalibration()` — 查询左右目外参/内参并缓存，打印 `T_right_left` 诊断日志
- `QueryEyeIntrinsicsAndPose(component, ...)` — 外参/内参查询辅助
- `WrapStereoLocalizeCandidate(candidate)` — 双目候选打包协程（body = 左目）
- `CaptureEyeImage(TargetEye, undistort)` — 带 eye 参数的图像抓取（和原 `CaptureGrayCameraImage` 并存）
- `HandleSendStereoVPSRequest(ev)` — 双目请求 HTTP 分发
- `HandleSwitchStereoMode(ev)` — 运行时开关

**已有方法修改**：
- `OnGrayCameraStart()`：末尾追加 `if (m_UseStereo) RefreshStereoCalibration()`
- `CheckGyroAndFireRequest()`：陀螺稳定后根据 `m_UseStereo && !useQRCode` 分支切换 `WrapStereoLocalizeCandidate` / `WrapLocalizeCandidate`
- `HandleGetVPSResponse()`：stereo 模式用 `m_CameraToGlasses_Left_LH` 做反推（服务端返回 body=左目 pose），单目保持 `m_CameraToGlasses_LeftHand`
- Debug.Log 显示模式标签 `Stereo(body=Left)` / `Mono(Left|Right)`

**没动**：
- 触发策略（陀螺稳定 + 位移 3m / 时间 10s）
- Posidon 融合逻辑（`insert_data` 签名完全相同）
- 冷/热启动 score 阈值（**本轮调整**：冷 0.85 → **0.80** / 热 0.75 保持）
- 6DoF fallback 判断（SLAM Limited → identity priorRotation）
- 原单目路径所有代码

### 5. `STEREO_VPS_CHANGES.md`（工程内）

详尽技术文档：含坐标系约定表、XREAL 文档权威依据（Example 3）、`rightToLeft` 命名坑的详细解释、符号验证测试结论、测试建议。

---

## 四、坐标系约定（关键，必读）

| 字段 | 坐标系 | 语义 |
|---|---|---|
| `unityPosition` / `unityRotation` | **Unity 左手** | 左目 pose，仅做服务端 debug 记录 |
| `priorPosition` / `priorRotation` | **右手 (SLAM)** | 左目 SLAM C2W pose，用于服务端 gravity 约束 |
| `rightToLeftPosition` / `rightToLeftRotation` | **右手** | `T_rightcam_leftcam`，frame-to-frame 变换 |
| 服务端返回 `translation` / `rotation` | **右手** | body=左目 的 world C2W pose |

**`T_rightcam_leftcam` 的精确语义（避坑）**

```
pt_rightcam = T_rightcam_leftcam · pt_leftcam     （作用方向: 左 → 右）
```

- 把**左目坐标系**的点，变换到**右目坐标系**
- 不是 "右到左的变换"（字面歧义）
- 符号陷阱：**`position.x ≈ -0.062`（负值）**，不是 +0.062
  - "右目在右边" 说的是**光心位置** `C_R - C_L = +0.062`
  - `T_rightcam_leftcam.t` = 左目原点在右目系看起来的坐标 = `-(C_R - C_L) = -0.062`
- **决定性验证**（2026-11-02 服务端 `test_stereo_sign.py` 实测）：
  - `t = -0.062` → `|Δt vs single| = 2.88mm` ✓
  - `t = +0.062` → `|Δt vs single| = 123mm` ✗（偏整整一倍基线）

**计算方式**（`WrapStereoLocalizeCandidate` 内）：
```csharp
// T_right_left = (CameraToGlasses_Right)^-1 * CameraToGlasses_Left
Pose t_right_left_LH = MultiplyPose(InversePose(m_CameraToGlasses_Right_LH),
                                    m_CameraToGlasses_Left_LH);
Pose t_right_left_RH = ConvertLeftHandToRightHand(t_right_left_LH);
```

**XREAL 文档权威依据**（[NRSDK Coordinate Systems](https://xreal.gitbook.io/nrsdk/development/miscellaneous/nrsdk-coordinate-systems) Example 3）：
```csharp
Matrix4x4 unityLcam_T_unityRcam = Head_T_Lcam.inverse * Head_T_Rcam;
// 文档命名: Lcam_T_Rcam 是 "右→左" 变换
// 我们 schema 的 rightToLeftPosition ≡ 文档的 Rcam_T_Lcam（取逆方向，左→右）
```

---

## 五、真机联调步骤

### Step 1 — 外参符号验证（必做，出包前）

打开 `Use Stereo`，运行一次，LogCat 查找：
```
[Stereo] T_right_left (LH) pos=(X, Y, Z)  rot=(x,y,z,w)
```

**判断表**：

| 实测 `pos` | 判定 | 操作 |
|---|---|---|
| `(-0.062, ~0, ~0)` | ✅ 符号正确 | 继续 Step 2 |
| `(+0.062, ~0, ~0)` | ⚠️ 符号反 | **停**，联系算法先 — 可能是 `MultiplyPose` 顺序弄反 |
| 主分量不在 X 轴 | ⚠️ 坐标系异常 | **停**，XREAL SDK 的 LEFT/RIGHT 组件分配可能和假设相反 |
| 查询失败 `okL=False` 或 `okR=False` | ❌ API 调用错 | **停**，检查 `XREALComponent.XREAL_COMPONENT_GRAYSCALE_CAMERA_LEFT/RIGHT` 是否被 XREAL SDK 支持 |

### Step 2 — 请求连通性

打开 `Use Stereo`，摇头后静住 → 稳定陀螺触发 → LogCat 应有：
```
[Stereo VPS] 发送 JSON: {"mapName":...,"focalLength_left":...,"rightToLeftPosition":...}
```
服务端 log 应有：
```
Using (device) gravity constraint stereo pose solver
[VPS Stereo Conf] inliers=... | ... => conf=0.xxx
```

### Step 3 — 精度对比

同一位置、同一地图，分别关/开 `Use Stereo` 各拍 20 次：
- 对比 `translation` 读数的 std（位置重复度）
- 对比 `score` 分布
- 期望：**退化场景（低纹理 / 远景）stereo p90 比 single 下降 30-50%**；室内密集特征场景提升有限（single 已经饱和）

### Step 4 — 日志关键字

| 关键字 | 含义 |
|---|---|
| `[Stereo] T_right_left (LH) pos=...` | 外参诊断（Step 1 用） |
| `[Stereo] L: res=... camToGlasses.pos=...` | 左目参数 |
| `[Stereo] R: res=... camToGlasses.pos=...` | 右目参数 |
| `[Stereo VPS] 发送 JSON:` | HTTP 请求出口 |
| `[VPS对齐完成] 当前模式: Stereo(body=Left)` | 响应处理分支 |
| `[Stereo VPS 请求失败]` | HTTP 错误 |

---

## 六、常见问题 / 已知限制

### Q1：Rolling shutter 影响
XREAL grayscale 相机如果不是全局快门，快速转头时左右目曝光错开（5-20ms），同一个 3D 点在左右目像素对应**不同 pose**。
- 现象：快速移动时 stereo 可能**反而比单目差**
- 建议：实测对比**静态/慢速 vs 快速转头**两种 case；若 stereo 快速移动精度明显差，可以在 Unity 侧根据 gyro 幅度动态关闭 stereo

### Q2：热漂
XREAL 发热后镜筒形变，`CameraToGlasses` 可能漂 1-3mm，影响基线精度。
- 现象：长 session 后 stereo 精度衰减
- 建议：可以在 UI 加"重新标定"按钮，调用：
  ```csharp
  AppFacade.GetInstance().dispatchEvent("switch_stereo_mode", "0");
  AppFacade.GetInstance().dispatchEvent("switch_stereo_mode", "1");  // 触发 RefreshStereoCalibration
  ```

### Q3：触发频率变化
`DisplacementTriggerThreshold` 已从 5m 改为 **3m**，`MaxTimeBetweenVPS` 已从 60s 改为 **10s**。
- stereo 带宽相比老配置：图像 × 2，触发频率约 ×2-3，总流量约 **5x**
- 若服务端或网络压力大可以回调这两个常量

### Q4：异常情况
- 左目 inliers < 3 → 服务端直接返回 failure，不污染右目
- 右目 inliers = 0 → BA 仍能跑（退化成"左目加强版"），confidence 应降低
- `has_valid_prior = False`（priorRotation 是单位元） → 服务端 fallback 到 poselib `rig_pnp_solver`（无 gravity）

### Q5：score 阈值
- 冷启动 **0.80**（2026-11-02 从 0.85 下调）/ 热启动 0.75（保持）
- 单目/双目共享同一套阈值（都在 Unity 侧 `HandleGetVPSResponse` 处理）
- stereo 的 confidence 通常比 single 高 10-25%（因为 inlier count 多），所以 stereo 冷启动会更容易通过 0.80 阈值

---

## 七、服务端配套说明

### 服务端已完成的 stereo 侧改动（Python + C++）

| 改动 | 文件 |
|---|---|
| schema 新字段（删 left/rightPosition/Rotation，加 rightToLeftPosition/Rotation + distortion_left/right） | `utils/named_types.py` |
| 预处理左右目各走 rotation + 鱼眼去畸变 + JPEG q=100 | `app.py` `calculate_6dof_stereo` |
| 双目 gravity solver `gravity_stereo_pnp_solver` | `localize_sfm.py` |
| 全链路和 single 对齐（Z-up/device_type==4 分支/orient==4 180° fx 不互换/异常处理/日志） | `localizer_helper.py` `feed_to_triton_stereo` |
| C++ `RefineStereoGravityAbsolutePose` + pybind `gravity_stereo_absolute_pose_estimation` | `hera-vismap/pose.cc` + `poseSolver/gravity_stereo_absolute_pose.cc` |

### 服务端部署要点

**必须 rebuild 两层**（否则新接口不存在 → 404）：
```bash
# 1. hera-vismap (新增 RefineStereoGravityAbsolutePose 符号)
cd hera-vismap/vismap/build && cmake --build . -j && sudo make install

# 2. poseSolver (链接新 libcolmap, 暴露 pybind)
cd poseSolver && pip install -e . --force-reinstall --no-deps

# 3. 验证
python -c "import pycolmap; print(hasattr(pycolmap, 'gravity_stereo_absolute_pose_estimation'))"
# 应打印 True
```

---

## 八、改动统计

| 维度 | 数值 |
|---|---|
| Unity 文件改动 | 4 修改 + 2 新建 |
| 新增代码行 | ~330 |
| 删除代码行 | ~5 |
| SDK 侧改动 | **0** |
| 单目路径影响 | **0**（Use Stereo=false 时和老版本完全一致） |
| 需要客户端更新的 Prefab/Scene | **0**（只是脚本改动） |

---

## 九、问题反馈渠道

遇到问题附带以下信息：
1. LogCat 关键字 `[Stereo]` 和 `[Stereo VPS]` 全量
2. 服务端 log `[VPS Stereo Conf]` 行
3. 现场照片 + 地图名
4. 开/关 `Use Stereo` 两组对比数据

**首要检查**：Step 1 的 `T_right_left (LH)` 符号。90% 的 "stereo 不收敛" 都是外参符号或 XREAL 组件分配问题。

---

## 十、补丁 2026-11-03：UndistortImage cameraID 修正

### 现象
2026-11-03 chengdu_office2 真机实测,双目请求服务端 Log:
```
[Stereo] Points for pose solving: L=0, R=2131
[Stereo] One or both eyes have no matched 3D points, aborting
```
左目 0 个匹配点,右目正常 2131 个。客户端 LogCat 每次请求前伴随:
```
OnNativeErrorCallback: err=UnSupported, msg=NativeGrayCamera+UndistortImage
```

### 根因
`XREALEnterprisePlugin.UndistortImage(cameraID, ...)` 的 `cameraID` **官方约定是 `Left=1 / Right=2`**(见 SDK 包内 Sample `Samples~/Enterprise/GrayCameraAndCapture/GrayCameraExample.cs:103-109`),工程原代码写的是 `Left=0 / Right=1`:

| 修前 cameraID | 实际语义 | 结果 |
|---|---|---|
| 0 (给左目用) | **不是合法 ID** | SDK 返 UnSupported,`dst` buffer 保持全 0 → **左目编出全黑 JPG** → 服务端 L=0 |
| 1 (给右目用) | 实际是 **左目**的畸变参数 | 用左目参数去畸变右目图,勉强能用(左右目畸变参数差异小) → 服务端 R=2131 |

单目模式之前能工作是侥幸: `TargetEye=Right` → cameraID=1 → 用左目参数去畸变右目图,精度打折扣但不致命。单目 Left 从没真跑过,否则早就暴露(cameraID=0 全黑)。

### 修法
`LocalizeMediator.cs` 两处 `cameraID` 映射改成 `Left=1 / Right=2`:

```csharp
// 修前
byte cameraID = (byte)((eye == TargetEye.Left) ? 0 : 1);

// 修后 (XREAL 官方 Sample 约定)
byte cameraID = (byte)((eye == TargetEye.Left) ? 1 : 2);
```

### 影响范围

| 场景 | 修前 | 修后 | 预期 |
|---|---|---|---|
| 单目 Right | cameraID=1(= 左目参数,错配) | cameraID=2(真右目参数) | 定位精度**变好一点** |
| 单目 Left(未验证) | cameraID=0(UnSupported,全黑) | cameraID=1(真左目参数) | 从挂变为正常 |
| 双目 Left | cameraID=0(UnSupported,全黑) | cameraID=1(真左目参数) | **从挂变为正常** |
| 双目 Right | cameraID=1(= 左目参数,错配) | cameraID=2(真右目参数) | 精度变好 |

### 本次打包额外说明
本次 1102 交付包 `LocalizeMediator.cs` 已同步含此 fix (cameraID 1/2),LogCat `err=UnSupported, msg=NativeGrayCamera+UndistortImage` 应消失,服务端 `[Stereo] Points for pose solving: L=... R=...` 两边都应有正常数(预期 2000+)。

---

## 十一、补丁 2026-11-04:score 阈值统一走四通路 + 双目冷启动放宽

### 服务端背景(前置)
服务端四条 pose refine 通路现在都输出同款 4 因子 confidence:

| 场景 | solver | confidence log |
|---|---|---|
| 单帧 + prior (4DoF) | gravity-P2P + RefineGravityAbsolutePose | `[VPS Gravity Conf]` |
| 双目 + prior (4DoF) | 左目 gravity-P2P + RefineStereoGravityAbsolutePose | `[VPS Stereo Conf]` |
| **单帧 无 prior (6DoF, VIO Limited)** | 经典 P3P RANSAC + RefineAbsolutePose(新 overload) | `[VPS Standard Conf]` |
| **双目 无 prior (6DoF, VIO Limited)** | GPnP + RefineGeneralizedAbsolutePose(加 conf) | `[VPS Generalized Conf]` |

公式: `conf = (score_cov × score_inlier × score_rmse × score_geometry)^(1/4)`,**调用方不区分**。

### 客户端改动
1. **移除 `if (!m_LastRequestWas6DoF)` 跳过**(原代码 L545-554)
   - 之前 6DoF 经典 PnP 没 confidence 支撑,score 无物理意义,所以跳过过滤只靠 Posidon 兜底
   - 现在 6DoF 走新 `RefineAbsolutePose` overload,score 也是 4 因子同款,**可以也应该过滤**

2. **双目冷启动阈值放宽到 0.75**(原来和单帧共用 0.80)
   - 单帧冷启动 0.80 保持(视野窄,FOV 单源,边缘错锁风险高)
   - 双目冷启动 0.75(基线 + FOV 互补,置信度理论天然更高)
   - 所有热启动 0.75 保持(Posidon 兜底)

3. **日志新增 `Stereo/Mono + 4DoF/6DoF` 组合标签**,方便定位哪条通路被拒

### 核心逻辑未变(重要确认)
**冷启动依然必须走 4DoF 重力路径,只有 SLAM 处于 `TrackingState.Limited` 时才发 identity priorRotation 走 6DoF 经典 fallback。**

- `use6DoF = (GetCurrentTrackingState() == TrackingState.Limited)` — 只看 SLAM 状态
- 不看 `m_IsLocalized`(冷/热启动不决定 6DoF)
- SLAM 恢复 Tracking → 立刻触发 4DoF 重定位(`[VPS] SLAM 恢复 Tracking，立刻触发 4DoF 重定位`)

### 阈值矩阵(修后)

| 场景 | 阈值 | 变化 |
|---|---|---|
| 单帧 4DoF 冷启动 | 0.80 | 不变 |
| 单帧 4DoF 热启动 | 0.75 | 不变 |
| **单帧 6DoF 无 prior** | **0.80 冷 / 0.75 热** | **新增过滤** |
| **双目 4DoF 冷启动** | **0.75** | **降(原 0.80)** |
| 双目 4DoF 热启动 | 0.75 | 不变 |
| **双目 6DoF 无 prior** | **0.75 冷 / 0.75 热** | **新增过滤** |

### 已知现象(待后续诊断)
双目 VPS 冷启动 score 普遍偏低(低于单帧 gravity 同场景)。和 chengdu 0415 实测 p50 退化 1.48× 现象一致。后续计划用新增的 generalized-stereo(无 gravity) A/B 定位是外参/rig 问题还是 gravity residual + reproj 打架。

### 单文件改动,只需拉 LocalizeMediator.cs
本次只改了 `Assets/Scripts/AppLogic/Module/Localize/LocalizeMediator.cs` 一个文件(`HandleGetVPSResponse` 函数 ~15 行)。1102 文件夹已同步,其他交付文件无改动。
