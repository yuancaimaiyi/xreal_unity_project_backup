# Unity 工程 Stereo Gravity VPS 改动交付清单

**日期**：2026-10-31
**目的**：让本工程支持服务端新上线的 `/vps/stereo` 双目重力约束接口。
**兼容性**：原单目 `/vps/single` 路径完全保留，默认走单目；需显式打开 stereo 开关。

## 开关方式

- **方式 A（Inspector 勾选）**：挂有 `LocalizeMediator` 的 GameObject → Inspector 把 `Use Stereo` 勾上。
- **方式 B（运行时切换）**：代码中 `AppFacade.GetInstance().dispatchEvent("switch_stereo_mode", "1");` 开，`"0"` 关。

**服务端 URL**：`HttpRequestManager` 新增字段 `stereoApiUrl`，默认 `https://vps.zybervision.cn/wayzoom/v1.2/vps/stereo`。Inspector 可改。

---

## 改动的文件（5 个 + 1 个新建）

### 1. 新建 `Assets/Scripts/Utility/StereoLocalizeTypes.cs`
- 新增 `VPSLocalize.StereoVPSRequestInfo`（左右目内参分开，加 `rightToLeftPosition/Rotation`）
- 新增 `VPSLocalize.StereoVPSRequestEvent`（含左右目 JPEG 字节）
- 单目的 `VPSRequestInfo` / `VPSRequestEvent` **一个字段都没动**

### 2. `Assets/Scripts/AppLogic/Core/AppEnum.cs`
- 加两个常量：`SEND_STEREO_VPS_REQUEST`、`SWITCH_STEREO_MODE`

### 3. `Assets/Scripts/Manager/HttpRequestManager.cs`
- 新增字段 `stereoApiUrl`
- 新增 `SendStereoVPSRequest(info, imgLeft, imgRight, onSuccess, onError)`
- 新增两个内部协程 `SendStereoVPSRequestCoroutine` / `PostMultipartStereoCoroutine`
  - 请求体字段名严格匹配服务端 `StereoLocalizeRequestData`（`focalLength_left/right`、`principalPoint_left/right`、`rightToLeftPosition/Rotation` 等）
  - `distortion_left/right` 未填（null）：客户端已通过 `XREALEnterprisePlugin.UndistortImage` 做完去畸变
  - multipart 字段名：`left_image` 和 `right_image`，服务端 `calculate_6dof_stereo` 的 `UploadFile` 参数名就是这两个
- 原 `SendVPSRequest` / `SendVPSRequestCoroutine` 一行没改

### 4. `Assets/Scripts/AppLogic/Module/Localize/LocalizeMediator.cs`
- 加字段 `m_UseStereo`、左右目各自的 `m_GrayResolution_Left/Right`、`m_GrayFocalLength_Left/Right`、`m_GrayPrincipalPoint_Left/Right`、`m_CameraToGlasses_Left_LH`/`_Right_LH`、`m_HasStereoCalibration`
- `onInit()` 多注册两个事件：`SEND_STEREO_VPS_REQUEST`、`SWITCH_STEREO_MODE`
- `OnGrayCameraStart()`：如果 stereo 开着，追加调用 `RefreshStereoCalibration()`
- 新增方法：
  - `RefreshStereoCalibration()`：查询左右目外参/内参并缓存，打印 `T_right_left`（基线应接近 ~62mm）
  - `QueryEyeIntrinsicsAndPose(component, ...)`：抽出来的查询辅助
  - `WrapStereoLocalizeCandidate(candidate)`：双目的候选打包协程（body = 左目）
  - `CaptureEyeImage(TargetEye eye, bool undistort)`：带 eye 参数的图像抓取（和原 `CaptureGrayCameraImage` 并存，不影响单目）
  - `HandleSendStereoVPSRequest(ev)`：双目请求的 HTTP 分发
  - `HandleSwitchStereoMode(ev)`：运行时开关
- `CheckGyroAndFireRequest`：陀螺稳定后，`m_UseStereo && !useQRCode` 走 `WrapStereoLocalizeCandidate`，否则走原 `WrapLocalizeCandidate`
- `HandleGetVPSResponse`：stereo 模式用 `m_CameraToGlasses_Left_LH` 做反推（服务端返回 body = 左目 pose），单目完全保持 `m_CameraToGlasses_LeftHand`
- Posidon 融合逻辑**没动**（输入还是 `glasses position/rotation`，和单目相同）

### 5. 无改动（但相关）
`MetalocVPSManager.cs`（SDK 侧）**没动**，SDK 1.0.1 保持原状。

---

## 坐标系 / 约定

| 字段 | 坐标系 |
|---|---|
| `unityPosition` / `unityRotation` | Unity 左手，仅做服务端 debug |
| `priorPosition` / `priorRotation` | **右手 (SLAM)**，左目 pose，用于服务端 gravity 约束 |
| `rightToLeftPosition` / `rightToLeftRotation` | **右手**，`T_rightcam_leftcam`（把左目坐标系的点搬到右目坐标系的变换） |
| 返回的 `translation` / `rotation` | **右手**，body=左目 world pose；SDK 内部 `ConvertRightHandToLeftHand` 转回 Unity |

### `rightToLeftPosition/Rotation` 的精确语义（避坑）

**变量名字面是 "right-to-left" 容易误读**。实际语义：

```
pt_rightcam = T_rightcam_leftcam · pt_leftcam    (作用方向: 左 → 右)
```

- 把**左目坐标系**的点，变换到**右目坐标系**
- 读作 "T from leftcam to rightcam" 或 "right eye frame expressed relative to left eye frame"
- 不是 "右到左的变换"

**符号直觉陷阱**：对 ~62mm 基线左右目，`position.x ≈ -0.062`（负值），**不是 +0.062**。
- "右目在右边" 说的是**光心位置** `C_R - C_L = +0.062`
- `T_rightcam_leftcam.t` = 左目原点在右目系看起来的坐标 = `-(C_R - C_L) = -0.062`
- 两套语义，符号刚好相反

### XREAL 文档权威依据

来自 [NRSDK Coordinate Systems](https://xreal.gitbook.io/nrsdk/development/miscellaneous/nrsdk-coordinate-systems)：

> "`GetDevicePoseFromHead` returns the 6dof extrinsics, as a transformation matrix, of a Device's coordinate frame **expressed in the Head coordinate frame**."

即 `CameraToGlasses_Left/Right`（Unity 代码里的变量名）= `Head_T_Lcam / Head_T_Rcam`（文档命名），存的是 **camera 原点在 Head 坐标系的 pose**（Unity 左手系）。

文档 **Example 3**（双目基线官方计算方式）：
```csharp
Matrix4x4 unityLcam_T_unityRcam = Head_T_Lcam.inverse * Head_T_Rcam;
// "Transform a vector from right camera to left camera"
```

注意文档命名方向 `Lcam_T_Rcam` 是 "右→左" 变换（下划线左边是 target）。
我们的 `rightToLeftPosition` ≡ 文档的 `Rcam_T_Lcam`（左→右，取其逆）。
Unity 代码 `MultiplyPose(InversePose(CameraToGlasses_Right), CameraToGlasses_Left)`
展开 = `Rcam_T_Head · Head_T_Lcam` = `Rcam_T_Lcam` = 服务端 `T_rightcam_leftcam`。✓

### 命名溯源一句话

> 服务端 schema 字段叫 `rightToLeftPosition/Rotation`，是沿用了服务端 C++ 代码里的习惯命名；Unity 侧和 Python 侧字段名一致，但**读法要按上面公式**，不要按字面猜方向。

---

## 测试建议

1. **先验证外参**：打开 `Use Stereo`，运行 app，看 LogCat 里 `[Stereo] T_right_left (LH) pos=...` 这行。
   - 预期（权威值来自 XREAL docs Example 3 `Head_T_Lcam.inverse * Head_T_Rcam`，取反得到 `Rcam_T_Lcam`）：
     - `pos.x` 约 **`-0.062`**（负值，±2mm），`pos.y`/`pos.z` 接近 0，rotation 近 `(0,0,0,1)`
   - 如果看到 `+0.062`：说明本次 `MultiplyPose` 顺序弄反了，但等价于 "左-右变换" 对调，服务端 BA 会报对称错；联系算法先停一下
   - 如果主分量**不在 X 轴**：XREAL 的 LEFT/RIGHT GRAYSCALE 组件分配可能和当前假设相反，先打日志对比两只眼各自的 `CameraToGlasses.position` 再决定
2. **发请求测连通性**：打开 stereo 开关，摇一下再静住 → log 里应看到 `[Stereo VPS] 发送 JSON: ...`，服务端应回 `[VPS Stereo Conf]`
3. **精度对比**：同一位置、同一地图，分别用单目和双目拍 20 次，看位置重复度和 score 分布
4. **退化场景**：走廊、远景（室外空旷）、单墙面 — 这些场景双目应救尾部（p90 显著降）

---

## 已知限制 / 后续项

- 服务端 stereo 接口要求 `priorRotation = 左目 SLAM pose`。目前 `WrapStereoLocalizeCandidate` 已经用 `glassesPos + glassesRot * CameraToGlasses_Left.pos` 推出左目 pose（和原单目逻辑一致），**但只有左目**（不是取左右目平均）
- rolling shutter：XREAL grayscale 相机如果不是全局快门，快速转头时左右目曝光错开，stereo 可能反而比单目差。实测时注意静态/慢速 vs 快速转头两组对比
- 热漂：XREAL 发热后 `CameraToGlasses` 可能有 1-3mm 漂移。可以尝试每隔 N 分钟或帧率变化时重新调一次 `RefreshStereoCalibration`
- 本次 **没动 SDK**（`metaloc-xreal-vps-sdk`）。SDK 升级留到下一轮 1.1.0 做
