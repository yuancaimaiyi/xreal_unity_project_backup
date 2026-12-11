#define WITH_TRANSFORM_DIRECTLY
using KleinEngine;
using LitJson;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.Management;
using AOT;
using ZXing;
using Unity.XR.XREAL;
using Unity.XR.XREAL.Enterprise.Samples;
using Unity.XR.XREAL.Enterprise;

using msQuaternion = System.Numerics.Quaternion;
using msVector3 = System.Numerics.Vector3;
using Quaternion = UnityEngine.Quaternion;
using Vector3 = UnityEngine.Vector3;
using VPSLocalize;
using ARLocation;
using System.IO;

namespace AppLogic
{
    public class CoroutineHelper : MonoBehaviour
    {
        private static CoroutineHelper _instance;
        public static CoroutineHelper Instance
        {
            get
            {
                if (_instance == null)
                {
                    GameObject go = new GameObject("CoroutineHelper");
                    _instance = go.AddComponent<CoroutineHelper>();
                    DontDestroyOnLoad(go);
                }
                return _instance;
            }
        }
    }

    public class LocalizeMediator : BaseMediator
    {
        // ==================== 🔴 动态配置控制 🔴 ====================
        public enum TargetEye { Left, Right }
        // 初始设为 Right，确保和你当前能运行的状态一致
        [SerializeField] private TargetEye m_TargetEye = TargetEye.Right;

        // 🔴 双目 stereo gravity VPS 开关。false=原单目路径（m_TargetEye 生效）；true=走双目路径
        [SerializeField] private bool m_UseStereo = false;

        // 🔴 VPS super (FlexGlue 高精度) 模式强制开关。
        // 冷启动默认走 super —— Posidon 对首帧无反向校验, 初始定位精度至关重要.
        // 热启动默认 normal (低延迟); 勾上 m_UseSuper 后热启动也强制 super.
        // 运行时切换: AppFacade.GetInstance().dispatchEvent("switch_super_mode", "1"/"0")
        [SerializeField] private bool m_UseSuper = false;

        // 🔴 冷启动降级逃生口。默认 false (冷启动走 super), 勾上后冷启动改走 normal.
        // 使用场景: super 服务端吞吐被打爆 / 弱网想抢速度 / 调试; 生产默认不要动.
        // 运行时切换: AppFacade.GetInstance().dispatchEvent("switch_force_normal_on_cold_start", "1"/"0")
        [SerializeField] private bool m_ForceNormalOnColdStart = false;

        private Matrix4x4 m_VpsToUnityMatrix = Matrix4x4.identity;
        private bool m_IsLocalized = false;
        private Pose m_RequestVioPoseSnapshot;
        private static LocalizeMediator s_instance;

        public LocalizeView localizeView;
        public Model6DoFInfo origin6DoFInfo = new Model6DoFInfo();
        public Model6DoFInfo startPosition = new Model6DoFInfo();

        DataRecorderUtility dataRecorderUtility;
        List<ChangeModelInfo> changemodelInfoVPSList = new List<ChangeModelInfo>();
        List<ChangeModelInfo> prefabchangeInfoListFromMedia = new List<ChangeModelInfo>();
        private bool isEnableCheck = false;

        MultiLocationFusion posidon_instance = new MultiLocationFusion();
        StatusCallback fusion_callback = null;
        LogsCallback logs_callback = null;
        public string log_stream;

        private const int JPEGQuality = 95;
        private float VPSRequestInterval = 5.0f;
        public float VPSRequestInterval_ { protected get { return VPSRequestInterval; } set { VPSRequestInterval = value; } }

        private bool CanLocate = false;
        private const float QRCodeRequestInterval = 2.0f;
        private float lastVPSRequestTime = 5.0f;
        private bool useQRCode = false;

        private const double StableGyroRotationRateTolerance = 0.35;
        private const int StableGyroFrameSize = 5;
        private const int StableGyroFrameIndex = StableGyroFrameSize / 2;
        private int stableGyroFrameCounter = 0;
        private const float GnssDesiredAccuracy = 1;

        private LocalizeCandidate localizeCandidate;
        private IBarcodeReader barCodeReader;

        private XREALGrayCameraTexture m_GrayCameraTexture;
        private bool m_UseGrayCamera = true;
        private bool m_IsGrayCameraReady = false;
        private byte[] m_UndistortedData;
        private Vector2Int m_GrayResolution;
        private Vector2 m_GrayFocalLength;
        private Vector2 m_GrayPrincipalPoint;

        private UnityEngine.InputSystem.Gyroscope m_NewGyroscope;
        private AndroidNativeCompass m_NativeCompass;
        private Tick m_VPSTick;
        private bool m_EnableUndistortion = true;

        private const float DisplacementTriggerThreshold = 3f;
        private const float MaxTimeBetweenVPS = 10f;
        private float m_LastVPSSuccessTime = -999f;
        private float m_AccumulatedDisplacement = 0f;
        private Vector3 m_PrevTickVIOPosition;
        private bool m_DisplacementTrackingActive = false;
        private bool m_IsVPSRequestInFlight = false;
        private bool m_LastInsertAccepted = false;
        private bool m_LastRequestWas6DoF = false;
        private TrackingState m_PrevTrackingState = TrackingState.Tracking;

        private Pose m_CameraToGlasses_LeftHand;
        private bool m_HasCameraToGlasses = false;

        // 🔴 双目模式下左右目各自的内参 + CameraToGlasses（Unity 左手系）
        private Vector2Int m_GrayResolution_Left,  m_GrayResolution_Right;
        private Vector2    m_GrayFocalLength_Left, m_GrayFocalLength_Right;
        private Vector2    m_GrayPrincipalPoint_Left, m_GrayPrincipalPoint_Right;
        private Pose       m_CameraToGlasses_Left_LH,  m_CameraToGlasses_Right_LH;
        private bool       m_HasStereoCalibration = false;

        public LocalizeMediator() { m_mediatorName = MEDIATOR.LOCALIZE; }

        protected bool initPosidon()
        {
            if (posidon_instance.start())
            {
                fusion_callback = new StatusCallback(GetFusionLocation);
                posidon_instance.callback_function(fusion_callback);
                logs_callback = new LogsCallback(GetFusionLog);
                posidon_instance.logs_callback(logs_callback);
                addModuleEvent("ReturnBackToMoveModel", PosidonMoveModelPositionCallback);
                addModuleEvent("ReturnBackToLogStream", PosidonLogStreamCallback);
                return true;
            }
            return false;
        }

        protected override void onInit()
        {
            s_instance = this;
            Debug.Log($"[LocalizeMediator] init for XREAL Ultra. TargetEye: {m_TargetEye}");

            // 🔴 注册切换事件：AppFacade.GetInstance().dispatchEvent("SWITCH_TARGET_EYE", "Left");
            addModuleEvent("SWITCH_TARGET_EYE", HandleSwitchTargetEye);

            addModuleEvent(ModuleEventType.SET_LOCALIZE_STATUS_TEXT, HandleSetLocalizeStatusText);
            addModuleEvent(ModuleEventType.UI_SET_LOCALIZE_BACKBTN, HandleSetLocalizeBackBth);
            addModuleEvent(ModuleEventType.UI_SET_LOCALIZE_BTN_STATUS, HandleSetLocalizeBtnStatus);
            addModuleEvent(ModuleEventType.SEND_MODEL_PREFAB_PARA, HandleGetModelPrefabsPara);
            addModuleEvent(ModuleEventType.SEND_VPS_REQUEST, HandleSendVPSRequest);
            addModuleEvent(ModuleEventType.SEND_STEREO_VPS_REQUEST, HandleSendStereoVPSRequest);
            addModuleEvent(ModuleEventType.SWITCH_STEREO_MODE, HandleSwitchStereoMode);
            addModuleEvent(ModuleEventType.SWITCH_SUPER_MODE, HandleSwitchSuperMode);
            addModuleEvent(ModuleEventType.SWITCH_FORCE_NORMAL_ON_COLD_START, HandleSwitchForceNormalOnColdStart);
            addModuleEvent(ModuleEventType.SET_QRCODE_VPS_MODE, HandleSetQRCodeVPSMode);
            addModuleEvent(ModuleEventType.SEND_QRCODE_VPS_REQUEST, HandleSendQRCodeVPSRequest);
            addModuleEvent(ModuleEventType.GET_VPS_RESPONSE, HandleGetVPSResponse);
            addModuleEvent(ModuleEventType.SEND_POI_INFO_FROM_AIMAP_POI, HandleSendPOIInfoFromAIMapPOI);
            addModuleEvent(ModuleEventType.UNLOAD_UNITY_ASSETS, HandleUnloadUnityAssets);
            addModuleEvent(ModuleEventType.ENABLE_CONSISTENCY_CHECK, HandleEnableConsistencyCheck);
            addModuleEvent("SendKBLoation", SendTestLoationCallback);
            addModuleEvent(ModuleEventType.SET_LOCALIZE_STATE, HandleSetLocalizeState);
            addModuleEvent(ModuleEventType.TRIGGER_VPS_REQUEST, HandleTriggerVPSRequest);
            addModuleEvent(ModuleEventType.TAKE_PIC, HandleTakePic);

            sendModuleEvent(ModuleEventType.MODULE_ENTER, MEDIATOR.AI_MAP_SCENE);

            InitializeVPS();
            InitializeGrayCamera();

            dataRecorderUtility = GameObject.FindObjectOfType<DataRecorderUtility>();
            if (SDKManager.IsEnableDataRecorder) dataRecorderUtility?.StartRecord(null);

            initPosidon();
            ARSession.stateChanged += OnTrackingStateChanged;

            m_VPSTick = TickManager.GetInstance().createTick(0.033f, () => { CheckAndSendVPSRequest(); }, null);
            m_VPSTick.start();

            // 扫描定位提示 UI
            var hintGO = new UnityEngine.GameObject("LocalizeScanHintUI");
            hintGO.AddComponent<LocalizeScanHintUI>();
            LocalizeScanHintUI.Instance.Show();
        }

        // ==================== 🔴 动态切换处理 🔴 ====================
        private void HandleSwitchTargetEye(EventObject ev)
        {
            string eye = ev.param as string;
            if (string.IsNullOrEmpty(eye)) return;

            TargetEye newEye = eye.Equals("Right", StringComparison.OrdinalIgnoreCase) ? TargetEye.Right : TargetEye.Left;
            if (m_TargetEye != newEye)
            {
                m_TargetEye = newEye;
                Debug.Log($"[LocalizeMediator] 切换到: {m_TargetEye}眼模式");
                if (m_IsGrayCameraReady) OnGrayCameraStart(); // 重新刷新内参和偏移
            }
        }

        private void OnGrayCameraStart()
        {
            m_IsGrayCameraReady = true;
            // 🔴 根据配置选择组件
            XREALComponent component = (m_TargetEye == TargetEye.Left)
                ? XREALComponent.XREAL_COMPONENT_GRAYSCALE_CAMERA_LEFT
                : XREALComponent.XREAL_COMPONENT_GRAYSCALE_CAMERA_RIGHT;

            Vector2Int size = Vector2Int.zero;
            XREALPlugin.GetDeviceResolution(component, ref size);
            m_GrayResolution = size;

            Vector2 fl = Vector2.zero;
            Vector2 pp = Vector2.zero;
            XREALPlugin.GetCameraIntrinsic(component, ref fl, ref pp);

            m_GrayFocalLength = fl;

            if (size.x > 0)
                m_GrayPrincipalPoint = new Vector2(size.x - pp.x, pp.y);
            else
                m_GrayPrincipalPoint = pp;

            Pose cameraToGlasses = new Pose();
            // 🔴 根据配置获取偏移
            if (XREALPlugin.GetDevicePoseFromHead(component, ref cameraToGlasses))
            {
                m_CameraToGlasses_LeftHand = cameraToGlasses;
                m_CameraToGlasses_LeftHand.rotation = Quaternion.Normalize(m_CameraToGlasses_LeftHand.rotation);
                m_HasCameraToGlasses = true;
                Debug.Log($"[{m_TargetEye}眼偏移获取成功]: {m_CameraToGlasses_LeftHand.position}");
            }

            // 🔴 双目模式：同时查询左右目的内参 + CameraToGlasses，缓存起来供 stereo 请求使用
            if (m_UseStereo) RefreshStereoCalibration();
        }

        // 查询左右目的内参、分辨率、CameraToGlasses（Unity 左手系），缓存到 m_*_Left / m_*_Right 字段
        private void RefreshStereoCalibration()
        {
            bool okL = QueryEyeIntrinsicsAndPose(XREALComponent.XREAL_COMPONENT_GRAYSCALE_CAMERA_LEFT,
                out m_GrayResolution_Left, out m_GrayFocalLength_Left, out m_GrayPrincipalPoint_Left,
                out m_CameraToGlasses_Left_LH);
            bool okR = QueryEyeIntrinsicsAndPose(XREALComponent.XREAL_COMPONENT_GRAYSCALE_CAMERA_RIGHT,
                out m_GrayResolution_Right, out m_GrayFocalLength_Right, out m_GrayPrincipalPoint_Right,
                out m_CameraToGlasses_Right_LH);
            m_HasStereoCalibration = okL && okR;
            if (m_HasStereoCalibration)
            {
                Debug.Log($"[Stereo] L: res={m_GrayResolution_Left} f={m_GrayFocalLength_Left} pp={m_GrayPrincipalPoint_Left} camToGlasses.pos={m_CameraToGlasses_Left_LH.position}");
                Debug.Log($"[Stereo] R: res={m_GrayResolution_Right} f={m_GrayFocalLength_Right} pp={m_GrayPrincipalPoint_Right} camToGlasses.pos={m_CameraToGlasses_Right_LH.position}");
                // 预览 T_right_left（Unity 左手系）
                // 命名/语义约定（和服务端 rightToLeftPosition/Rotation 保持一致）：
                //   T_rightcam_leftcam = 把左目坐标系下的点搬到右目坐标系的变换
                //   作用方向：pt_rightcam = T_rightcam_leftcam · pt_leftcam  (左 → 右)
                //   变量名字面是 "right to left" 容易误读成 "右到左的变换"，实际是 "右目相对左目" 的 frame-to-frame
                // 直观数值：基线 ~62mm, position.x ≈ -0.062, y/z ≈ 0, rotation 近 identity
                //   （.x 是负值不是正值 — "右目在右边" 是光心位置; 坐标系变换的平移是光心位置的相反数）
                Pose t_right_left_LH = MultiplyPose(InversePose(m_CameraToGlasses_Right_LH), m_CameraToGlasses_Left_LH);
                Debug.Log($"[Stereo] T_right_left (LH) pos={t_right_left_LH.position}  rot={t_right_left_LH.rotation}");
            }
            else
            {
                Debug.LogError($"[Stereo] 外参查询失败, okL={okL} okR={okR}");
            }
        }

        private bool QueryEyeIntrinsicsAndPose(XREALComponent component,
            out Vector2Int resolution, out Vector2 focalLength, out Vector2 principalPoint,
            out Pose camToGlassesLH)
        {
            resolution = Vector2Int.zero; focalLength = Vector2.zero; principalPoint = Vector2.zero;
            camToGlassesLH = Pose.identity;

            Vector2Int size = Vector2Int.zero;
            if (!XREALPlugin.GetDeviceResolution(component, ref size) || size.x <= 0) return false;
            resolution = size;

            Vector2 fl = Vector2.zero, pp = Vector2.zero;
            XREALPlugin.GetCameraIntrinsic(component, ref fl, ref pp);
            focalLength = fl;
            // 和单目同款：图像左右镜像后主点 x 轴翻转
            principalPoint = (size.x > 0) ? new Vector2(size.x - pp.x, pp.y) : pp;

            Pose ctg = new Pose();
            if (!XREALPlugin.GetDevicePoseFromHead(component, ref ctg)) return false;
            ctg.rotation = Quaternion.Normalize(ctg.rotation);
            camToGlassesLH = ctg;
            return true;
        }

        private void OnGrayCameraStop() { m_IsGrayCameraReady = false; }

        private static TrackingState GetCurrentTrackingState()
        {
            var sub = XRGeneralSettings.Instance?.Manager?.activeLoader
                          ?.GetLoadedSubsystem<XRSessionSubsystem>();
            return sub?.trackingState ?? TrackingState.None;
        }

        public void CheckAndSendVPSRequest()
        {
            if (!CanLocate) return;

            TrackingState trackingState = GetCurrentTrackingState();

            // None：VIO完全失效，屏蔽所有请求
            if (trackingState == TrackingState.None)
            {
                m_PrevTrackingState = trackingState;
                return;
            }

            // 冷启动阶段 + Limited：Posidon第一帧无反向校验且6DoF无score过滤，双重盲区，屏蔽
            if (!m_IsLocalized && trackingState == TrackingState.Limited)
            {
                m_PrevTrackingState = trackingState;
                return;
            }

            // SLAM从 Limited/None 恢复到 Tracking：立刻强制重定位修正漂移
            if (m_IsLocalized
                && m_PrevTrackingState != TrackingState.Tracking
                && trackingState == TrackingState.Tracking)
            {
                m_AccumulatedDisplacement = DisplacementTriggerThreshold;
                m_LastVPSSuccessTime = -999f;
                Debug.Log("[VPS] SLAM 恢复 Tracking，立刻触发 4DoF 重定位");
            }

            m_PrevTrackingState = trackingState;

            if (useQRCode || !m_IsLocalized)
            {
                // QR码模式或冷启动阶段：定时+陀螺稳定触发（此时 trackingState 已确保为 Tracking）
                lastVPSRequestTime += Time.deltaTime;
                if (lastVPSRequestTime > (useQRCode ? QRCodeRequestInterval : VPSRequestInterval))
                    CheckGyroAndFireRequest(resetTimer: true);
            }
            else
            {
                // 定位后：5m位移或60s时间触发
                // Limited 状态走此路径，WrapLocalizeCandidate 内会切换为 6DoF（identity priorRotation）
                long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (HttpRequestManager.HeadPoseHelper.GetHeadPoseAtTime((ulong)nowMs, out Vector3 curPos, out Quaternion _))
                {
                    if (m_DisplacementTrackingActive)
                        m_AccumulatedDisplacement += Vector3.Distance(curPos, m_PrevTickVIOPosition);
                    m_DisplacementTrackingActive = true;
                    m_PrevTickVIOPosition = curPos;
                }

                bool distanceTrigger = m_AccumulatedDisplacement >= DisplacementTriggerThreshold;
                bool timeTrigger = (Time.time - m_LastVPSSuccessTime) > MaxTimeBetweenVPS;
                if (distanceTrigger || timeTrigger)
                    CheckGyroAndFireRequest(resetTimer: false);
            }
        }

        private void CheckGyroAndFireRequest(bool resetTimer)
        {
            if (m_IsVPSRequestInFlight) return;
            float rotMag = (m_NewGyroscope != null) ? m_NewGyroscope.angularVelocity.ReadValue().magnitude : 0;
            if (rotMag < StableGyroRotationRateTolerance)
            {
                stableGyroFrameCounter++;
                if (stableGyroFrameCounter == StableGyroFrameIndex) CollectLocalizeData();
                else if (stableGyroFrameCounter == StableGyroFrameSize)
                {
                    if (resetTimer) lastVPSRequestTime = 0;
                    if (m_UseStereo && !useQRCode)
                        CoroutineHelper.Instance.StartCoroutine(WrapStereoLocalizeCandidate(localizeCandidate));
                    else
                        CoroutineHelper.Instance.StartCoroutine(WrapLocalizeCandidate(localizeCandidate, useQRCode));
                    stableGyroFrameCounter = 0;
                }
            }
            else stableGyroFrameCounter = 0;
        }

        // 双目分支：同时拍左右目图像 + 查询外参 + 组 StereoVPSRequestEvent
        IEnumerator WrapStereoLocalizeCandidate(LocalizeCandidate candidate)
        {
            if (!m_HasStereoCalibration)
            {
                // 可能第一次 OnGrayCameraStart 时 m_UseStereo 还没打开；补一次
                RefreshStereoCalibration();
                if (!m_HasStereoCalibration)
                {
                    Debug.LogWarning("[Stereo VPS] 左右目外参未就绪，放弃本次请求");
                    yield break;
                }
            }

            long imgTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            byte[] imgLeft  = CaptureEyeImage(TargetEye.Left,  undistort: true);
            byte[] imgRight = CaptureEyeImage(TargetEye.Right, undistort: true);
            if (imgLeft == null || imgRight == null)
            {
                Debug.LogWarning("[Stereo VPS] 左右目图像抓取失败");
                yield break;
            }

            if (!HttpRequestManager.HeadPoseHelper.GetHeadPoseAtTime((ulong)imgTs, out Vector3 imgGlassesPos, out Quaternion imgGlassesRot))
            {
                Debug.LogWarning("[Stereo VPS] 图像时刻 VIO 查询失败，放弃本次请求");
                yield break;
            }
            m_RequestVioPoseSnapshot = new Pose(imgGlassesPos, imgGlassesRot);

            // Body = 左目：左目 pose = glasses * CameraToGlasses_Left
            Vector3 leftCamPos  = imgGlassesPos + imgGlassesRot * m_CameraToGlasses_Left_LH.position;
            Quaternion leftCamRot = imgGlassesRot * m_CameraToGlasses_Left_LH.rotation;
            candidate.timestampMs = imgTs;
            candidate.position = leftCamPos;
            candidate.rotation = leftCamRot;

            // 左目 SLAM pose（右手系），服务端 gravity 用
            Pose leftCamPose_LH = new Pose(leftCamPos, leftCamRot);
            Pose leftCamPose_RH = ConvertLeftHandToRightHand(leftCamPose_LH);

            // T_right_left = (CameraToGlasses_Right)^-1 * CameraToGlasses_Left（Unity 左手系），再转右手给服务端
            // 语义：T_rightcam_leftcam 把左目坐标系的点搬到右目坐标系（左 → 右，frame-to-frame 变换）
            //   pt_rightcam = T_rightcam_leftcam · pt_leftcam
            //   对 ~62mm 基线左右目: position.x ≈ -0.062（光心位置是 +0.062，frame-to-frame 平移取其相反数）
            //   变量名 rightToLeft 来自服务端 schema 字段名, 保持一致不要改读法
            Pose t_right_left_LH = MultiplyPose(InversePose(m_CameraToGlasses_Right_LH), m_CameraToGlasses_Left_LH);
            Pose t_right_left_RH = ConvertLeftHandToRightHand(t_right_left_LH);

            // Limited → 6DoF (identity priorRotation)。stereo 服务端在 priorRotation 无效时会 fallback 到 poselib rig_pnp_solver
            bool use6DoF = (GetCurrentTrackingState() == TrackingState.Limited);
            m_LastRequestWas6DoF = use6DoF;
            if (use6DoF) Debug.Log("[Stereo VPS] SLAM Limited → identity priorRotation（服务端 fallback）");

            StereoVPSRequestInfo info = new StereoVPSRequestInfo
            {
                timestamp = candidate.timestampMs,
                focalLength_left     = m_GrayFocalLength_Left,
                resolution_left      = m_GrayResolution_Left,
                principalPoint_left  = m_GrayPrincipalPoint_Left,
                focalLength_right    = m_GrayFocalLength_Right,
                resolution_right     = m_GrayResolution_Right,
                principalPoint_right = m_GrayPrincipalPoint_Right,
                unityPosition  = candidate.position,
                unityRotation  = candidate.rotation,
                priorPosition  = leftCamPose_RH.position,
                priorRotation  = use6DoF ? new Quaternion(0f, 0f, 0f, 1f) : leftCamPose_RH.rotation,
                rightToLeftPosition = t_right_left_RH.position,
                rightToLeftRotation = t_right_left_RH.rotation,
                deviceOrientation = candidate.deviceOrientation,
                gnss = candidate.gnss,
                compass = candidate.compass,
                trackingState = m_IsLocalized ? 1 : 0,
                // 冷启动恒走 super (Posidon 对首帧无反向校验, 初始精度至关重要); 热启动按 m_UseSuper
                mode = ResolveVpsMode()
            };

            AppFacade.GetInstance().dispatchEvent(ModuleEventType.SEND_STEREO_VPS_REQUEST,
                new StereoVPSRequestEvent { requestInfo = info, imageLeft = imgLeft, imageRight = imgRight });
        }

        private void CollectLocalizeData()
        {
            if (localizeCandidate == null) localizeCandidate = new LocalizeCandidate();

            // 只采集慢变量；VIO位姿和图像在 WrapLocalizeCandidate 里同一时刻采集，保证时间戳严格对齐
            localizeCandidate.deviceOrientation = Input.deviceOrientation;

            if (Input.location.status == LocationServiceStatus.Running)
            {
                var loc = Input.location.lastData;
                localizeCandidate.gnss = new GnssData { isValid = true, latitude = loc.latitude, longitude = loc.longitude };
            }
            else { localizeCandidate.gnss = new GnssData { isValid = false }; }

            localizeCandidate.compass = new CompassData { isValid = Input.compass.enabled, trueHeading = Input.compass.trueHeading };
        }

        IEnumerator WrapLocalizeCandidate(LocalizeCandidate candidate, bool isQR)
        {
            if (isQR) yield break;

            // 时间戳在 GetTextures() 前取，对准图像帧的实际捕获时刻
            // SDK 的 GrayCameraDataFrame.timeStamp 硬编码为 0 不可用，只能用系统时钟近似
            // 早于 CaptureGrayCameraImage() 取可避免 GPU blit+undistort+encode (~20-50ms) 引入的偏移
            long imgTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            byte[] img = CaptureGrayCameraImage(true);
            if (img == null) yield break;
            if (!HttpRequestManager.HeadPoseHelper.GetHeadPoseAtTime((ulong)imgTs, out Vector3 imgGlassesPos, out Quaternion imgGlassesRot))
            {
                Debug.LogWarning("[VPS] 图像时刻 VIO 查询失败，放弃本次请求");
                yield break;
            }

            m_RequestVioPoseSnapshot = new Pose(imgGlassesPos, imgGlassesRot);
            candidate.timestampMs = imgTs;
            candidate.position = m_HasCameraToGlasses
                ? imgGlassesPos + imgGlassesRot * m_CameraToGlasses_LeftHand.position
                : imgGlassesPos;
            candidate.rotation = m_HasCameraToGlasses
                ? imgGlassesRot * m_CameraToGlasses_LeftHand.rotation
                : imgGlassesRot;

            Pose unityCamPose = new Pose(candidate.position, candidate.rotation);
            Pose rightHandCamPose = ConvertLeftHandToRightHand(unityCamPose);

            // SLAM Limited → identity priorRotation 触发服务端 6DoF 经典 VPS（不依赖重力先验）
            // SLAM Tracking → 真实 priorRotation 触发 4DoF 重力约束 VPS
            bool use6DoF = (GetCurrentTrackingState() == TrackingState.Limited);
            m_LastRequestWas6DoF = use6DoF;
            if (use6DoF)
                Debug.Log("[VPS] SLAM Limited → 6DoF 经典模式（identity priorRotation）");

            VPSRequestInfo info = new VPSRequestInfo
            {
                timestamp = candidate.timestampMs,
                focalLength = m_GrayFocalLength,
                resolution = m_GrayResolution,
                principalPoint = m_GrayPrincipalPoint,
                unityPosition = candidate.position,
                unityRotation = candidate.rotation,
                priorPosition = rightHandCamPose.position,
                priorRotation = use6DoF ? new Quaternion(0f, 0f, 0f, 1f) : rightHandCamPose.rotation,
                deviceOrientation = candidate.deviceOrientation,
                gnss = candidate.gnss,
                compass = candidate.compass,
                trackingState = m_IsLocalized ? 1 : 0,
                // 冷启动恒走 super (Posidon 对首帧无反向校验, 初始精度至关重要); 热启动按 m_UseSuper
                mode = ResolveVpsMode()
            };

            AppFacade.GetInstance().dispatchEvent(ModuleEventType.SEND_VPS_REQUEST, new VPSRequestEvent { requestInfo = info, image = img });
        }

        private void HandleGetVPSResponse(EventObject ev)
        {
            VPSResponseData data = ev.param as VPSResponseData;
            if (data == null || data.causeValue != 0) return;
            string reqMode = m_UseStereo ? "Stereo" : "Mono";
            string priorMode = m_LastRequestWas6DoF ? "6DoF无prior" : "4DoF有prior";
            string matcherMode = ResolveVpsMode();
            Debug.Log($"[VPS返回] 得分={data.score}，模式={reqMode}/{priorMode}/{matcherMode}");
            // 2026-11-04 起服务端四通路 (gravity-single/gravity-stereo/standard-single/generalized-stereo)
            // 都走 4 因子 confidence (score_cov × score_inlier × score_rmse × score_geometry)^(1/4),
            // 不管有无 prior、单/双目, score 都有意义 — 6DoF 无 prior 不再跳过过滤.
            //
            // 冷启动 (!m_IsLocalized): Posidon 无反向校验能力, 阈值严挡边缘错锁
            //   - 单帧 0.80 (视野窄, FOV 单源, 边缘错锁风险高)
            //   - 双目 0.75 (基线 + FOV 互补, 冷启动置信度天然更高, 阈值可松)
            // 热启动 (m_IsLocalized): Posidon 兜底, 统一 0.75 保证成功率
            float scoreGate = m_IsLocalized ? 0.75f : (m_UseStereo ? 0.75f : 0.80f);
            if (data.score < scoreGate)
            {
                Debug.LogWarning($"[VPS] 得分 {data.score:F3} 低于阈值 {scoreGate} (模式={reqMode}, 启动={(m_IsLocalized ? "热" : "冷")}), 拒绝");
                return;
            }

            Pose cameraInVps_Left = ConvertRightHandToLeftHand(new Pose(data.translation, data.rotation));

            // Stereo 模式：服务端返回的是 body=左目的 world pose，用左目 CameraToGlasses 推回 glasses
            // 单目模式：沿用 m_CameraToGlasses_LeftHand（由 m_TargetEye 决定的那只眼）
            Pose camToGlassesForInverse;
            bool hasExtrinsic;
            if (m_UseStereo && m_HasStereoCalibration)
            {
                camToGlassesForInverse = m_CameraToGlasses_Left_LH;
                hasExtrinsic = true;
            }
            else
            {
                camToGlassesForInverse = m_CameraToGlasses_LeftHand;
                hasExtrinsic = m_HasCameraToGlasses;
            }

            Pose glassesInVps_Left = cameraInVps_Left;
            if (hasExtrinsic)
            {
                Pose glassesToCamera = InversePose(camToGlassesForInverse);
                glassesInVps_Left = MultiplyPose(cameraInVps_Left, glassesToCamera);
            }

            bool wasLocalized = m_IsLocalized;
            Matrix4x4 prevMatrix = m_VpsToUnityMatrix;

            m_VpsToUnityMatrix = Matrix4x4.TRS(m_RequestVioPoseSnapshot.position, m_RequestVioPoseSnapshot.rotation, Vector3.one)
                                 * Matrix4x4.TRS(glassesInVps_Left.position, glassesInVps_Left.rotation, Vector3.one).inverse;
            m_IsLocalized = true;

            string modeTag = m_UseStereo ? "Stereo(body=Left)" : $"Mono({m_TargetEye})";
            Debug.Log($"[VPS对齐完成] 当前模式: {modeTag}");

            // insert_data 同步执行，Posidon 内部优化后立即回调 GetFusionLocation
            // GetFusionLocation 接受时：覆盖 m_VpsToUnityMatrix 为融合矩阵，设 m_LastInsertAccepted=true
            // GetFusionLocation 拒绝时：提前返回，m_LastInsertAccepted 保持 false
            m_LastInsertAccepted = false;
            posidon_instance.insert_data(m_RequestVioPoseSnapshot.position, m_RequestVioPoseSnapshot.rotation, glassesInVps_Left.position, glassesInVps_Left.rotation);

            if (!m_LastInsertAccepted && wasLocalized)
            {
                // 离群点：恢复上次Posidon融合矩阵，不更新模型，避免跳变
                m_VpsToUnityMatrix = prevMatrix;
                Debug.LogWarning("[VPS] Posidon判为离群点，保留上次融合矩阵，跳过模型更新");
            }
            else
            {
                UpdateAllModels();
            }
            dataRecorderUtility?.HandleVPSResponse(data);
        }

        private void UpdateAllModels()
        {
            if (!m_IsLocalized || prefabchangeInfoListFromMedia == null) return;
            LocalizeScanHintUI.Instance?.Hide();
            changemodelInfoVPSList.Clear();
            foreach (var item in prefabchangeInfoListFromMedia)
            {
                Vector3 worldPos = m_VpsToUnityMatrix.MultiplyPoint3x4(item.pos);
                Quaternion worldRot = m_VpsToUnityMatrix.rotation * Quaternion.Euler(item.eulerAngle);
                changemodelInfoVPSList.Add(new ChangeModelInfo
                {
                    modelId = item.modelId,
                    pos = worldPos,
                    eulerAngle = worldRot.eulerAngles,
                    scale = item.scale
                });
            }
            sendModuleEvent(ModuleEventType.LOADING_MODELS, changemodelInfoVPSList);
        }

        // 带 eye 参数的版本，供 stereo 请求使用；单目请求继续用 CaptureGrayCameraImage() (走 m_TargetEye)
        private byte[] CaptureEyeImage(TargetEye eye, bool undistort)
        {
            if (!m_IsGrayCameraReady || m_GrayCameraTexture == null) return null;
            var texs = m_GrayCameraTexture.GetTextures();
            int texIndex = (eye == TargetEye.Left) ? 0 : 1;
            if (texs == null || texs.Length <= texIndex) return null;
            Texture2D src = texs[texIndex] as Texture2D;
            if (src == null) return null;

            RenderTexture rt = RenderTexture.GetTemporary(src.width, src.height, 0);
            Graphics.Blit(src, rt);
            Texture2D res = new Texture2D(src.width, src.height, TextureFormat.R8, false);
            RenderTexture.active = rt;
            res.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0);
            res.Apply();
            RenderTexture.active = null;
            RenderTexture.ReleaseTemporary(rt);

            byte[] data = MirrorData(res.GetRawTextureData(), src.width, src.height);
            if (undistort)
            {
                byte[] dst = new byte[data.Length];
                IntPtr ptr = Marshal.AllocHGlobal(data.Length); Marshal.Copy(data, 0, ptr, data.Length);
                // XREAL 官方约定 Left=1 / Right=2 (Samples~/Enterprise/GrayCameraAndCapture/GrayCameraExample.cs:103-109)
                // 原来写 0/1 → cameraId=0 不合法, SDK 抛 err=UnSupported, dst 不被填 → 左目全黑
                byte cameraID = (byte)((eye == TargetEye.Left) ? 1 : 2);
                XREALEnterprisePlugin.UndistortImage(cameraID, ptr, data.Length, dst);
                Marshal.FreeHGlobal(ptr); data = dst;
            }
            Texture2D jpg = new Texture2D(src.width, src.height, TextureFormat.R8, false);
            jpg.LoadRawTextureData(data);
            byte[] final = jpg.EncodeToJPG(JPEGQuality);
            UnityEngine.Object.DestroyImmediate(res); UnityEngine.Object.DestroyImmediate(jpg);
            return final;
        }

        private byte[] CaptureGrayCameraImage(bool undistort)
        {
            if (!m_IsGrayCameraReady || m_GrayCameraTexture == null) return null;
            var texs = m_GrayCameraTexture.GetTextures();

            // 🔴 动态选择纹理索引
            int texIndex = (m_TargetEye == TargetEye.Left) ? 0 : 1;
            if (texs == null || texs.Length <= texIndex) return null;
            Texture2D src = texs[texIndex] as Texture2D;
            if (src == null) return null;  // 首帧未到达时 texture 为 null

            RenderTexture rt = RenderTexture.GetTemporary(src.width, src.height, 0);
            Graphics.Blit(src, rt);
            Texture2D res = new Texture2D(src.width, src.height, TextureFormat.R8, false);
            RenderTexture.active = rt;
            res.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0);
            res.Apply();
            RenderTexture.active = null;
            RenderTexture.ReleaseTemporary(rt);

            byte[] data = MirrorData(res.GetRawTextureData(), src.width, src.height);
            if (undistort)
            {
                byte[] dst = new byte[data.Length];
                IntPtr ptr = Marshal.AllocHGlobal(data.Length); Marshal.Copy(data, 0, ptr, data.Length);
                // XREAL 官方约定 Left=1 / Right=2 (Samples~/Enterprise/GrayCameraAndCapture/GrayCameraExample.cs:103-109)
                byte cameraID = (byte)((m_TargetEye == TargetEye.Left) ? 1 : 2);
                XREALEnterprisePlugin.UndistortImage(cameraID, ptr, data.Length, dst);
                Marshal.FreeHGlobal(ptr); data = dst;
            }
            Texture2D jpg = new Texture2D(src.width, src.height, TextureFormat.R8, false);
            jpg.LoadRawTextureData(data);
            byte[] final = jpg.EncodeToJPG(JPEGQuality);
            UnityEngine.Object.DestroyImmediate(res); UnityEngine.Object.DestroyImmediate(jpg);
            return final;
        }

        // ==================== 其余通用方法 (保持不变) ====================
        private void InitializeVPS()
        {
            barCodeReader = new BarcodeReader();
            localizeCandidate = new LocalizeCandidate { hasXRCpuImage = false };
            var gyro = UnityEngine.InputSystem.Gyroscope.current;
            if (gyro != null) { InputSystem.EnableDevice(gyro); m_NewGyroscope = gyro; }
            if (Input.location.isEnabledByUser) Input.location.Start(GnssDesiredAccuracy);
        }

        private void InitializeGrayCamera()
        {
            m_GrayCameraTexture = XREALGrayCameraTexture.CreateSingleton();
            if (m_GrayCameraTexture != null)
            {
                m_GrayCameraTexture.OnStartCapture += OnGrayCameraStart;
                m_GrayCameraTexture.OnStopCapture += OnGrayCameraStop;
                m_GrayCameraTexture.StartCapture();
            }
        }

        private void HandleSendVPSRequest(EventObject ev)
        {
            var re = ev.param as VPSRequestEvent;
            m_IsVPSRequestInFlight = true;
            HttpRequestManager.Instance.SendVPSRequest(
                re.requestInfo,
                re.image,
                (resp) =>
                {
                    m_IsVPSRequestInFlight = false;
                    var data = JsonMapper.ToObject<VPSResponseData>(resp);
                    if (data != null)
                        AppFacade.GetInstance().dispatchEvent(ModuleEventType.GET_VPS_RESPONSE, data);
                },
                (err, code) =>
                {
                    m_IsVPSRequestInFlight = false;
                    Debug.LogError($"[VPS请求失败] {err} (code={code})");
                });
        }

        private void HandleSendStereoVPSRequest(EventObject ev)
        {
            var re = ev.param as StereoVPSRequestEvent;
            if (re == null || re.imageLeft == null || re.imageRight == null) return;
            m_IsVPSRequestInFlight = true;
            HttpRequestManager.Instance.SendStereoVPSRequest(
                re.requestInfo, re.imageLeft, re.imageRight,
                (resp) =>
                {
                    m_IsVPSRequestInFlight = false;
                    var data = JsonMapper.ToObject<VPSResponseData>(resp);
                    if (data != null)
                        AppFacade.GetInstance().dispatchEvent(ModuleEventType.GET_VPS_RESPONSE, data);
                },
                (err, code) =>
                {
                    m_IsVPSRequestInFlight = false;
                    Debug.LogError($"[Stereo VPS 请求失败] {err} (code={code})");
                });
        }

        private void HandleSwitchStereoMode(EventObject ev)
        {
            // param: "1"/"true"/"on" 开 stereo，否则关
            string s = ev.param as string;
            bool on = (s == "1" || s == "true" || s == "on");
            if (m_UseStereo != on)
            {
                m_UseStereo = on;
                Debug.Log($"[LocalizeMediator] stereo 模式切换: {m_UseStereo}");
                if (m_UseStereo && m_IsGrayCameraReady) RefreshStereoCalibration();
            }
        }

        // 运行时切换 super: AppFacade.GetInstance().dispatchEvent("switch_super_mode", "1"/"0")
        // 只影响热启动; 冷启动走 super/normal 由 m_ForceNormalOnColdStart 决定
        private void HandleSwitchSuperMode(EventObject ev)
        {
            string s = ev.param as string;
            bool on = (s == "1" || s == "true" || s == "on");
            if (m_UseSuper != on)
            {
                m_UseSuper = on;
                Debug.Log($"[LocalizeMediator] super 模式强制开关 (热启动): {m_UseSuper}");
            }
        }

        // 运行时切换冷启动降级: AppFacade.GetInstance().dispatchEvent("switch_force_normal_on_cold_start", "1"/"0")
        // 默认 false, 保持冷启动走 super; 打开后冷启动改走 normal (服务端吞吐爆了 / 弱网逃生口)
        private void HandleSwitchForceNormalOnColdStart(EventObject ev)
        {
            string s = ev.param as string;
            bool on = (s == "1" || s == "true" || s == "on");
            if (m_ForceNormalOnColdStart != on)
            {
                m_ForceNormalOnColdStart = on;
                Debug.LogWarning($"[LocalizeMediator] 冷启动降级开关: {m_ForceNormalOnColdStart} " +
                                 (on ? "(冷启动改走 normal, 首帧精度可能下降, 注意!)" : "(恢复冷启动 super)"));
            }
        }

        // 决定本次请求走 "normal" 还是 "super":
        //   冷启动 (!m_IsLocalized) → m_ForceNormalOnColdStart ? "normal" : "super"
        //     (默认 super —— Posidon 对首帧无反向校验, 初始精度至关重要)
        //   热启动                  → m_UseSuper ? "super" : "normal"
        private string ResolveVpsMode()
        {
            if (!m_IsLocalized) return m_ForceNormalOnColdStart ? "normal" : "super";
            return m_UseSuper ? "super" : "normal";
        }

        private void HandleSetLocalizeState(EventObject ev) => CanLocate = !CanLocate;
        private void HandleTakePic(EventObject ev)
        {
            if (m_IsLocalized) m_AccumulatedDisplacement = DisplacementTriggerThreshold;
            else lastVPSRequestTime = 999;
        }
        private void HandleTriggerVPSRequest(EventObject ev)
        {
            if (m_IsLocalized) m_AccumulatedDisplacement = DisplacementTriggerThreshold;
            else lastVPSRequestTime = 999;
        }
        private void HandleGetModelPrefabsPara(EventObject ev) { prefabchangeInfoListFromMedia.Clear(); var list = ev.param as List<ChangeModelInfo>; if (list != null) prefabchangeInfoListFromMedia.AddRange(list); }
        private void HandleSetLocalizeStatusText(EventObject ev) { if (localizeView != null && ev.param != null) localizeView.SetStatusText(ev.param.ToString()); }
        private void HandleSetLocalizeBackBth(EventObject ev) { }
        private void HandleSetLocalizeBtnStatus(EventObject ev) { if (localizeView != null && ev.param != null) localizeView.LocalizeSwitchBtnText.text = ev.param.ToString(); }
        private void HandleSetQRCodeVPSMode(EventObject ev) { string s = ev.param as string; useQRCode = (s == "1"); }
        private void HandleSendQRCodeVPSRequest(EventObject ev) { var re = ev.param as QRCodeVPSRequestEvent; SDKManager.SendQRCodeVPSRequest(JsonUtility.ToJson(re.requestInfo), JsonUtility.ToJson(re.qrcodeInfo)); }
        private void HandleSendPOIInfoFromAIMapPOI(EventObject ev) { var buildingInfos = ev.param as List<POIInfoInUnity>; if (buildingInfos != null) sendModuleEvent(ModuleEventType.GET_POI_POS_IN_UNITY, buildingInfos); }
        private void HandleUnloadUnityAssets(EventObject obj)
        {
            m_IsLocalized = false;
            m_AccumulatedDisplacement = 0f;
            m_DisplacementTrackingActive = false;
            stableGyroFrameCounter = 0;
            m_IsVPSRequestInFlight = false;
            m_LastInsertAccepted = false;
            m_LastRequestWas6DoF = false;
            m_PrevTrackingState = TrackingState.Tracking;
            changemodelInfoVPSList.Clear();
            prefabchangeInfoListFromMedia.Clear();
            LocalizeScanHintUI.Instance?.Show();
        }
        private void HandleEnableConsistencyCheck(EventObject ev) { isEnableCheck = (bool)ev.param; }
        private void SendTestLoationCallback(EventObject ev) { }
        private void PosidonMoveModelPositionCallback(EventObject ev) { UpdateAllModels(); }
        private void PosidonLogStreamCallback(EventObject ev) { }
        protected void OnTrackingStateChanged(ARSessionStateChangedEventArgs args) { }
        private byte[] MirrorData(byte[] d, int w, int h) { byte[] m = new byte[d.Length]; for (int y = 0; y < h; y++) { int row = y * w; for (int x = 0; x < w; x++) m[row + (w - 1 - x)] = d[row + x]; } return m; }
        private Pose ConvertLeftHandToRightHand(Pose lp) => new Pose(new Vector3(lp.position.x, -lp.position.y, lp.position.z), new Quaternion(lp.rotation.x, -lp.rotation.y, lp.rotation.z, -lp.rotation.w));
        private Pose ConvertRightHandToLeftHand(Pose rp) => new Pose(new Vector3(rp.position.x, -rp.position.y, rp.position.z), new Quaternion(rp.rotation.x, -rp.rotation.y, rp.rotation.z, -rp.rotation.w));
        private Pose MultiplyPose(Pose a, Pose b) => new Pose(a.position + a.rotation * b.position, a.rotation * b.rotation);
        private Pose InversePose(Pose p) { Quaternion invR = Quaternion.Inverse(p.rotation); return new Pose(invR * -p.position, invR); }
        [MonoPInvokeCallback(typeof(StatusCallback))]
        public static void GetFusionLocation(FusionStatus status)
        {
            if (!status.valid || s_instance == null) return;
            if (status.latest_is_outliner)
            {
                Debug.LogWarning("[Posidon] 当前帧为离群点，跳过矩阵更新");
                return;
            }

            // Posidon 输出 T_vps←vio (src=VIO, dst=VPS)，取逆得到 T_unity←vps
            Quaternion qSrc2Dst = new Quaternion(
                (float)status.quaternion_src2dst[0],
                (float)status.quaternion_src2dst[1],
                (float)status.quaternion_src2dst[2],
                (float)status.quaternion_src2dst[3]);
            Vector3 tSrc2Dst = new Vector3(
                (float)status.translation_src2dst[0],
                (float)status.translation_src2dst[1],
                (float)status.translation_src2dst[2]);

            Quaternion qInv = Quaternion.Inverse(qSrc2Dst);
            Vector3 tInv = qInv * (-tSrc2Dst);

            s_instance.m_VpsToUnityMatrix = Matrix4x4.TRS(tInv, qInv, Vector3.one);
            s_instance.m_IsLocalized = true;
            s_instance.m_LastInsertAccepted = true;

            // Posidon接受此帧 → 重置位移计数器、陀螺稳定帧计数，以当前点为新起点
            s_instance.m_AccumulatedDisplacement = 0f;
            s_instance.m_DisplacementTrackingActive = false;
            s_instance.stableGyroFrameCounter = 0;
            s_instance.m_LastVPSSuccessTime = Time.time;

            Debug.Log($"[Posidon] 多帧融合矩阵已更新，t={tInv}, q={qInv}，位移计数器已清零");
        }
        [MonoPInvokeCallback(typeof(LogsCallback))] private static void GetFusionLog(string logs) { }
        public override void onRemove() { if (m_VPSTick != null) m_VPSTick.stop(); if (m_GrayCameraTexture != null) m_GrayCameraTexture.StopCapture(); base.onRemove(); }
    }
}