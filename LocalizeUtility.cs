//#define ROATED_IN_DEVICE

using AppLogic;
using KleinEngine;
using System;
using System.Collections;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using ZXing;
using Unity.XR.XREAL;
using Unity.XR.XREAL.Enterprise.Samples;
using Unity.XR.XREAL.Enterprise;
using System.Collections.Generic;

namespace VPSLocalize
{
    [Serializable]
    public class GnssData
    {
        public bool isValid;
        public bool isSimulated;
        public float latitude;
        public float longitude;
        public float altitude;
        public float horizontalAccuracy;
        public float verticalAccuracy;
        public override string ToString()
        {
            return "lat: " + latitude + ", lon: " + longitude + ", alt: " + altitude +
                ", ha: " + horizontalAccuracy + ", va: " + verticalAccuracy;
        }
    }

    [Serializable]
    public class CompassData
    {
        public bool isValid;
        public float trueHeading;
        public float headingAccuracy;

        public override string ToString()
        {
            return "thd: " + trueHeading + ", hda: " + headingAccuracy;
        }
    }

    public class LocalizeCandidate
    {
        public long timestampMs;
        public bool hasXRCpuImage;
        public XRCpuImage xrCpuImage;
        public float rotationRate;
        public Vector3 position;
        public Quaternion rotation;
        public DeviceOrientation deviceOrientation;
        public GnssData gnss;
        public CompassData compass;

        public override string ToString()
        {
            return "LocalizeCandidate: \n" + "ts(ms): " + timestampMs + " rr: " + rotationRate.ToString() + " pos: " + position.ToString() + " rot: " + rotation.ToString() +
                " orit: " + deviceOrientation.ToString() + " gnss: " + gnss.ToString() + " compass" + compass.ToString();
        }
    }

    [Serializable]
    public class VPSRequestInfo
    {
        public long timestamp;
        public Vector2 focalLength;
        public Vector2Int resolution;
        public Vector2 principalPoint;
        public Vector3 unityPosition;
        public Quaternion unityRotation;
        public Vector3 priorPosition;
        public Quaternion priorRotation;
        public DeviceOrientation deviceOrientation;
        public GnssData gnss;
        public CompassData compass;
        // VPS协议字段：0=冷启动(首次VPS定位前), 1=热启动(已首次定位，priorRotation Yaw在VPS坐标系下有效)
        // 与Unity XR的TrackingState enum无关，由m_IsLocalized决定
        public int trackingState;
        // VPS 定位模式: "normal" (默认, 低延迟) | "super" (高精度 FlexGlue, 低纹理/重复结构)
        // 冷启动恒走 super (Posidon 对首帧无反向校验); 热启动默认 normal, 由 m_UseSuper 覆盖
        public string mode = "normal";

        public override string ToString()
        {
            return "VPSRequestInfo: \n" + "ts: " + timestamp.ToString() +
                "fl: " + focalLength.ToString() + " res: " + resolution.ToString() + " pp: " + principalPoint.ToString() +
                "\npripos: " + priorPosition.ToString() + " prirot: " + priorRotation.ToString() + " orit: " + deviceOrientation.ToString() +
                "\ngnss: " + gnss.ToString() + " com: " + compass.ToString() + " trackingState: " + trackingState.ToString();
        }
    }

    [Serializable]
    public class QRCodeInfo
    {
        public string text;
        public Vector2[] coordinates;
    }

    [Serializable]
    public class VPSRequestEvent
    {
        public VPSRequestInfo requestInfo;
        public byte[] image;
    }

    [Serializable]
    public class QRCodeVPSRequestEvent
    {
        public VPSRequestInfo requestInfo;
        public QRCodeInfo qrcodeInfo;
    }

    public enum EnumCauseValue : int
    {
        Success = 0,
        LocalizationFailed = 1,
        OutOfLocalizableArea = 2,
        InvalidParameter = 3,
        IllegalAppKey = 401,
        UnauthorizedAppKey = 403,
        ParseError = 404,
        InternalServerError = 500,
    }

    [Serializable]
    public class VPSResponseData
    {
        public EnumCauseValue causeValue;
        public string description;
        public Int64 timestamp;
        public Vector3 translation;
        public Quaternion rotation;
        public float[] covariance;
        public string mapName;
        public string mapID;
        public Vector3 unityPosition;
        public Quaternion unityRotation;
        public Int64 escapedTime;

        // 🔴 必须添加此字段，否则下方逻辑会报错
        public float score;

        public override string ToString()
        {
            return "VPSResponseData{" +
                    "causeValue=" + causeValue +
                    ", description='" + description + '\'' +
                    ", score=" + score + // 打印日志时建议带上
                    ", timestamp=" + timestamp +
                    ", translation=" + translation +
                    ", rotation=" + rotation +
                    ", covariance=" + covariance +
                    ", mapName='" + mapName + '\'' +
                    ", mapID='" + mapID + '\'' +
                    ", unityPosition=" + unityPosition +
                    ", unityRotation=" + unityRotation +
                    ", escapedTime=" + escapedTime +
                    '}';
        }
    }

    public class LocalizeUtility : MonoBehaviour
    {
        private ARCameraManager cameraManager;
        private IBarcodeReader barCodeReader;

        private const int VPSImageWidth = 640;
        private const int VPSImageHeight = 480;
        private const int JPEGQuality = 95;

        private float VPSRequestInterval = 5.0f;
        public float VPSRequestInterval_
        {
            protected get { return VPSRequestInterval; }
            set { VPSRequestInterval = value; }
        }

        public bool CanLocate = true;
        private const float QRCodeRequestInterval = 2.0f;
        private float lastVPSRequestTime = 5.0f;

        private bool useQRCode = false;

        private const double StableGyroRotationRateTolerance = 0.35;
        private const int StableGyroFrameSize = 5;
        private const int StableGyroFrameIndex = StableGyroFrameSize / 2;
        private int stableGyroFrameCounter = 0;

        private const float GnssDesiredAccuracy = 1;

        private LocalizeCandidate localizeCandidate;

        private Vector2Int resolution;
        private Vector2 focalLength;
        private Vector2 principalPoint;

        private int cropX;
        private int cropY;
        private int cropW;
        private int cropH;

        private XRCameraIntrinsics originalIntrinsics;

        // 灰度相机相关
        private XREALGrayCameraTexture m_GrayCameraTexture;
        private bool m_UseGrayCamera = true;
        private bool m_IsGrayCameraReady = false;
        private byte[] m_UndistortedData;

        private Vector2Int m_GrayResolution;
        private Vector2 m_GrayFocalLength;
        private Vector2 m_GrayPrincipalPoint;

        public bool UseGrayCamera => m_UseGrayCamera && m_IsGrayCameraReady;
        public Vector2Int GrayResolution => m_GrayResolution;
        public Vector2 GrayFocalLength => m_GrayFocalLength;
        public Vector2 GrayPrincipalPoint => m_GrayPrincipalPoint;

        public void OnEnable()
        {
            return;
            Debug.Log("[LocalizeUtility] OnEnable 被调用");

            cameraManager = FindObjectOfType<ARCameraManager>();

            // 🔴 订阅 RGB 相机的帧事件（作为降级方案）
            if (cameraManager != null)
            {
                cameraManager.frameReceived += OnARCameraFrameReceived;
                Debug.Log("[LocalizeUtility] 已订阅 ARCamera 帧事件");
            }

            Input.gyro.enabled = true;
            Input.compass.enabled = true;

            if (Input.location.isEnabledByUser)
            {
                Input.location.Start(GnssDesiredAccuracy);
            }

            stableGyroFrameCounter = 0;
            localizeCandidate = new LocalizeCandidate
            {
                hasXRCpuImage = false,
            };
            barCodeReader = new BarcodeReader();

            // 初始化灰度相机
            if (m_UseGrayCamera)
            {
                InitializeGrayCamera();
            }
        }
        private void OnDisable()
        {
            Debug.Log("[LocalizeUtility] OnDisable - 清理资源");

            // 取消订阅 ARCamera 帧事件
            if (cameraManager != null)
            {
                cameraManager.frameReceived -= OnARCameraFrameReceived;
            }

            // 清理灰度相机资源
            if (m_GrayCameraTexture != null)
            {
                m_GrayCameraTexture.OnStartCapture -= OnGrayCameraStart;
                m_GrayCameraTexture.OnStopCapture -= OnGrayCameraStop;
                m_GrayCameraTexture.StopCapture();
                m_GrayCameraTexture = null;
            }
        }
        // 🔴 RGB 相机帧回调（降级方案）
        private void OnARCameraFrameReceived(ARCameraFrameEventArgs eventArgs)
        {
            // 如果灰度相机可用，优先使用灰度相机，不需要 RGB 相机的帧
            if (m_UseGrayCamera && m_IsGrayCameraReady)
            {
                return;
            }

            // 降级：使用 RGB 相机
            Debug.Log("[LocalizeUtility] OnARCameraFrameReceived - 使用 RGB 相机降级方案");

            // 这里可以添加原有的 RGB 相机处理逻辑
            // 例如：获取内参、触发 VPS 请求等
        }
        // 初始化灰度相机
        private void InitializeGrayCamera()
        {
            Debug.Log("[LocalizeUtility] 初始化灰度相机...");

            try
            {
                m_GrayCameraTexture = XREALGrayCameraTexture.CreateSingleton();

                if (m_GrayCameraTexture == null)
                {
                    Debug.LogError("[LocalizeUtility] 创建灰度相机失败，降级使用RGB相机");
                    m_UseGrayCamera = false;
                    return;
                }

                m_GrayCameraTexture.OnStartCapture += OnGrayCameraStart;
                m_GrayCameraTexture.OnStopCapture += OnGrayCameraStop;
                m_GrayCameraTexture.StartCapture();

                Debug.Log("[LocalizeUtility] 灰度相机启动请求已发送");
            }
            catch (Exception e)
            {
                Debug.LogError($"[LocalizeUtility] 初始化灰度相机异常: {e.Message}");
                m_UseGrayCamera = false;
            }
        }

        private void OnGrayCameraStart()
        {
            Debug.Log("[LocalizeUtility] 灰度相机启动成功回调");
            m_IsGrayCameraReady = true;
            SetupGrayCameraIntrinsics();
        }

        private void OnGrayCameraStop()
        {
            Debug.Log("[LocalizeUtility] 灰度相机停止回调");
            m_IsGrayCameraReady = false;
        }

        // 获取灰度相机内参
        private void SetupGrayCameraIntrinsics()
        {
            try
            {
                XREALComponent component = XREALComponent.XREAL_COMPONENT_GRAYSCALE_CAMERA_LEFT;

                Vector2Int size = Vector2Int.zero;
                bool hasResolution = XREALPlugin.GetDeviceResolution(component, ref size);

                if (!hasResolution || size.x == 0 || size.y == 0)
                {
                    Debug.LogWarning("[LocalizeUtility] 获取灰度相机分辨率失败，使用默认值");
                    m_GrayResolution = new Vector2Int(640, 480);
                }
                else
                {
                    m_GrayResolution = size;
                }

                Matrix4x4 projectionMatrix = Matrix4x4.identity;
                XREALPlugin.GetCameraProjectionMatrix(component, 0.1f, 100f, ref projectionMatrix);

                m_GrayFocalLength = new Vector2(projectionMatrix[0, 0], projectionMatrix[1, 1]);
                m_GrayPrincipalPoint = new Vector2(projectionMatrix[0, 2], projectionMatrix[1, 2]);

                Debug.Log($"[LocalizeUtility] 灰度相机内参: res={m_GrayResolution.x}x{m_GrayResolution.y}, fx={m_GrayFocalLength.x}, fy={m_GrayFocalLength.y}, cx={m_GrayPrincipalPoint.x}, cy={m_GrayPrincipalPoint.y}");

                XRCameraIntrinsics grayIntrinsics = new XRCameraIntrinsics(
                    m_GrayFocalLength,
                    m_GrayPrincipalPoint,
                    new Vector2Int(m_GrayResolution.x, m_GrayResolution.y)
                );

                SetXRCameraIntrinsics(grayIntrinsics);
            }
            catch (Exception e)
            {
                Debug.LogError($"获取灰度相机内参失败: {e.Message}");
            }
        }

        // 从灰度相机获取图像
        private byte[] CaptureGrayCameraImage()
        {
            if (!m_IsGrayCameraReady || m_GrayCameraTexture == null)
            {
                return null;
            }

            try
            {
                var dataFrames = m_GrayCameraTexture.GetDataFrames();
                if (dataFrames == null || dataFrames.Length == 0) return null;

                GrayCameraDataFrame frame = dataFrames[0];
                if (frame.rawData == IntPtr.Zero) return null;

                int width = (int)frame.width;
                int height = (int)frame.height;
                if (width <= 0 || height <= 0) return null;

                int byteLen = width * height;

                byte[] grayData = new byte[byteLen];
                Marshal.Copy(frame.rawData, grayData, 0, byteLen);

                byte[] processedData = UndistortGrayImage(grayData, width, height);
                return ConvertGrayToJPEG(processedData ?? grayData, width, height);
            }
            catch (Exception e)
            {
                Debug.LogError($"捕获灰度图像失败: {e.Message}");
                return null;
            }
        }

        // 畸变矫正
        private byte[] UndistortGrayImage(byte[] grayData, int width, int height)
        {
            try
            {
                IntPtr srcPtr = Marshal.AllocHGlobal(grayData.Length);
                Marshal.Copy(grayData, 0, srcPtr, grayData.Length);

                int byteLen = width * height;
                if (m_UndistortedData == null || m_UndistortedData.Length != byteLen)
                {
                    m_UndistortedData = new byte[byteLen];
                }

                XREALEnterprisePlugin.UndistortImage(1, srcPtr, byteLen, m_UndistortedData);
                Marshal.FreeHGlobal(srcPtr);

                return m_UndistortedData;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"畸变矫正失败: {e.Message}");
                return grayData;
            }
        }

        // 灰度转JPEG
        private byte[] ConvertGrayToJPEG(byte[] grayData, int width, int height)
        {
            Texture2D tempTexture = null;
            try
            {
                tempTexture = new Texture2D(width, height, TextureFormat.R8, false);
                tempTexture.LoadRawTextureData(grayData);
                tempTexture.Apply();
                return tempTexture.EncodeToJPG(85);
            }
            catch (Exception e)
            {
                Debug.LogError($"转换JPEG失败: {e.Message}");
                return grayData;
            }
            finally
            {
                if (tempTexture != null) Destroy(tempTexture);
            }
        }

        public void TakePic()
        {
            lastVPSRequestTime = 10000;
        }

        public void SetLocalState()
        {
            CanLocate = !CanLocate;
            Debug.Log("定位 " + CanLocate);
        }

#if UNITY_ANDROID || UNITY_IOS
        public void OnPreRender()
        {
            return;
            if (!CanLocate) return;
            var useQRCodeSnap = useQRCode;

            lastVPSRequestTime += Time.deltaTime;
            if (lastVPSRequestTime > (useQRCodeSnap ? QRCodeRequestInterval : VPSRequestInterval))
            {
                bool isThisFrameStable = (Input.gyro.rotationRateUnbiased.magnitude < StableGyroRotationRateTolerance);
                if (!isThisFrameStable)
                {
                    if (localizeCandidate != null && localizeCandidate.hasXRCpuImage)
                    {
                        localizeCandidate.xrCpuImage.Dispose();
                        localizeCandidate.hasXRCpuImage = false;
                    }
                    stableGyroFrameCounter = 0;
                    return;
                }

                stableGyroFrameCounter++;
                if (stableGyroFrameCounter == StableGyroFrameIndex)
                {
                    if (localizeCandidate == null)
                    {
                        localizeCandidate = new LocalizeCandidate();
                    }

                    localizeCandidate.timestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                    if (Camera.main != null)
                    {
                        localizeCandidate.position = Camera.main.transform.position;
                        localizeCandidate.rotation = Camera.main.transform.rotation;
                    }
                    localizeCandidate.deviceOrientation = Input.deviceOrientation;

                    if (Input.location.status == LocationServiceStatus.Running)
                    {
                        var locationData = Input.location.lastData;
                        localizeCandidate.gnss = new GnssData
                        {
                            isValid = true,
                            isSimulated = false,
                            longitude = locationData.longitude,
                            latitude = locationData.latitude,
                            altitude = locationData.altitude,
                            horizontalAccuracy = locationData.horizontalAccuracy,
                            verticalAccuracy = locationData.verticalAccuracy
                        };
                    }
                    else
                    {
                        localizeCandidate.gnss = new GnssData
                        {
                            isValid = false,
                            isSimulated = false,
                            longitude = 0,
                            latitude = 0,
                            altitude = 0,
                            horizontalAccuracy = 0,
                            verticalAccuracy = 0
                        };
                    }

                    if (Input.compass.enabled)
                    {
                        localizeCandidate.compass = new CompassData
                        {
                            isValid = true,
                            trueHeading = Input.compass.trueHeading,
                            headingAccuracy = Input.compass.headingAccuracy
                        };
                    }
                    else
                    {
                        localizeCandidate.compass = new CompassData
                        {
                            isValid = false,
                            trueHeading = 0,
                            headingAccuracy = 0
                        };
                    }

                    if (cameraManager != null && cameraManager.TryAcquireLatestCpuImage(out XRCpuImage cpuImage))
                    {
                        localizeCandidate.xrCpuImage = cpuImage;
                        localizeCandidate.hasXRCpuImage = true;
                    }
                    else
                    {
                        stableGyroFrameCounter = 0;
                    }
                }
                else if (stableGyroFrameCounter == StableGyroFrameSize)
                {
                    if (localizeCandidate != null && localizeCandidate.deviceOrientation != DeviceOrientation.Unknown)
                    {
                        lastVPSRequestTime = 0;
                        StartCoroutine(WrapLocalizeCandidate(localizeCandidate, useQRCodeSnap));
                        if (localizeCandidate.hasXRCpuImage)
                        {
                            localizeCandidate.xrCpuImage.Dispose();
                            localizeCandidate.hasXRCpuImage = false;
                        }
                        stableGyroFrameCounter = 0;
                    }
                    else
                    {
                        Debug.Log("LocalizeUtility: device orientation not statified for vps:" + (localizeCandidate != null ? localizeCandidate.deviceOrientation.ToString() : "null"));
                    }
                }
            }
        }
#endif

        public void SetQRCodeVPSMode(bool enable)
        {
            useQRCode = enable;
        }

        public void SetXRCameraIntrinsics(XRCameraIntrinsics cameraIntrinsics)
        {
            Debug.Log("LocalizeUtility: setXRCameraIntrinsics called");
            Debug.Log($"🔧 SetXRCameraIntrinsics called: {cameraIntrinsics.resolution[0]}x{cameraIntrinsics.resolution[1]}");

            if (cameraIntrinsics.resolution[0] <= 0 || cameraIntrinsics.resolution[1] <= 0)
            {
                Debug.LogError("❌ Invalid camera intrinsics resolution!");
                return;
            }
            originalIntrinsics = cameraIntrinsics;

            float w = cameraIntrinsics.resolution[0];
            float h = cameraIntrinsics.resolution[1];
            float fx = cameraIntrinsics.focalLength.x;
            float fy = cameraIntrinsics.focalLength.y;
            float px = cameraIntrinsics.principalPoint.x;
            float py = cameraIntrinsics.principalPoint.y;
            const float outputAspect = (float)VPSImageWidth / (float)VPSImageHeight;
            float rawAspect = w / h;
            Debug.Log($"📐 Original: {w}x{h}, fx={fx:F2}, fy={fy:F2}, px={px:F2}, py={py:F2}");

            if (rawAspect > outputAspect)
            {
                float r = (float)h / VPSImageHeight;
                fx /= r;
                fy /= r;
                py /= r;
                cropW = (int)(h * outputAspect);
                cropX = (int)((w - cropW) / 2.0f);
                px = (px - cropX) / r;
                cropY = 0;
                cropH = (int)h;
            }
            else if (rawAspect < outputAspect)
            {
                float r = (float)w / VPSImageWidth;
                fx /= r;
                fy /= r;
                px /= r;
                cropH = (int)(w / outputAspect);
                cropY = (int)((h - cropH) / 2.0f);
                py = (py - cropY) / r;
                cropX = 0;
                cropW = (int)w;
            }
            else
            {
                float r = (float)w / VPSImageWidth;
                fx /= r;
                fy /= r;
                px /= r;
                py /= r;
                cropX = 0;
                cropY = 0;
                cropW = (int)w;
                cropH = (int)h;
            }

            resolution.x = VPSImageWidth;
            resolution.y = VPSImageHeight;
            principalPoint.x = px;
            principalPoint.y = py;
            focalLength.x = fx;
            focalLength.y = fy;
            Debug.Log($"✅ crop: x={cropX}, y={cropY}, w={cropW}, h={cropH}");
        }

        // 修改 WrapLocalizeCandidate
        IEnumerator WrapLocalizeCandidate(LocalizeCandidate candidate, bool useQRCodeSnap)
        {
            Debug.Log("LocalizeUtility: wrapLocalizeCandidate called");

            // 二维码模式单独处理
            if (useQRCodeSnap)
            {
                yield return HandleQRCodeMode(candidate);
                if (candidate.hasXRCpuImage)
                {
                    candidate.xrCpuImage.Dispose();
                    candidate.hasXRCpuImage = false;
                }
                stableGyroFrameCounter = 0;
                yield break;
            }

            byte[] imageData = null;

            // 优先使用灰度相机
            if (m_UseGrayCamera && m_IsGrayCameraReady)
            {
                imageData = CaptureGrayCameraImage();
                Debug.Log("[LocalizeUtility] 使用灰度相机图像");
            }

            // 降级：使用 RGB 相机
            if (imageData == null && candidate.hasXRCpuImage)
            {
                Debug.Log("[LocalizeUtility] 使用 RGB 相机图像（降级）");

                byte[] rgbImageData = null;
                yield return CaptureRGBImageCoroutine(candidate, (result) => { rgbImageData = result; });
                imageData = rgbImageData;
            }

            if (imageData == null)
            {
                Debug.LogError("[LocalizeUtility] 无法获取图像");
                if (candidate.hasXRCpuImage)
                {
                    candidate.xrCpuImage.Dispose();
                    candidate.hasXRCpuImage = false;
                }
                stableGyroFrameCounter = 0;
                yield break;
            }

            // 构建 VPS 请求
            var priorPosition = candidate.position;
            var priorRotation = candidate.rotation;
            priorPosition.y = -priorPosition.y;
            priorRotation.y = -priorRotation.y;
            priorRotation.w = -priorRotation.w;

            Vector2Int useResolution;
            Vector2 useFocalLength;
            Vector2 usePrincipalPoint;

            if (m_UseGrayCamera && m_IsGrayCameraReady)
            {
                useResolution = m_GrayResolution;
                useFocalLength = m_GrayFocalLength;
                usePrincipalPoint = m_GrayPrincipalPoint;
                Debug.Log($"[LocalizeUtility] 使用灰度相机内参: {useResolution.x}x{useResolution.y}");
            }
            else
            {
                useResolution = resolution;
                useFocalLength = focalLength;
                usePrincipalPoint = principalPoint;
            }

            AppFacade.GetInstance().dispatchEvent(
                ModuleEventType.SEND_VPS_REQUEST,
                new VPSRequestEvent
                {
                    requestInfo = new VPSRequestInfo
                    {
                        timestamp = candidate.timestampMs,
                        focalLength = useFocalLength,
                        resolution = useResolution,
                        principalPoint = usePrincipalPoint,
                        unityPosition = candidate.position,
                        unityRotation = candidate.rotation,
                        priorPosition = priorPosition,
                        priorRotation = priorRotation,
                        deviceOrientation = candidate.deviceOrientation,
                        gnss = candidate.gnss,
                        compass = candidate.compass
                    },
                    image = imageData
                }
            );

            if (candidate.hasXRCpuImage)
            {
                candidate.xrCpuImage.Dispose();
                candidate.hasXRCpuImage = false;
            }
            stableGyroFrameCounter = 0;
        }

        // RGB 图像捕获协程 - 使用回调返回数据
        private IEnumerator CaptureRGBImageCoroutine(LocalizeCandidate candidate, System.Action<byte[]> onComplete)
        {
            if (cropW <= 0 || cropH <= 0)
            {
                Debug.LogError($"Invalid crop dimensions: {cropW}x{cropH}");
                if (candidate.hasXRCpuImage)
                {
                    candidate.xrCpuImage.Dispose();
                    candidate.hasXRCpuImage = false;
                }
                stableGyroFrameCounter = 0;
                onComplete?.Invoke(null);
                yield break;
            }

            DateTime timestart_Texture = DateTime.Now;

            XRCpuImage.ConversionParams conversionParams = new XRCpuImage.ConversionParams
            {
                inputRect = new RectInt(cropX, cropY, cropW, cropH),
                outputDimensions = new Vector2Int(VPSImageWidth, VPSImageHeight),
                outputFormat = TextureFormat.RGB24,
                transformation = XRCpuImage.Transformation.MirrorX
            };

            var request = candidate.xrCpuImage.ConvertAsync(conversionParams);

            while (!request.status.IsDone())
            {
                yield return null;
            }

            if (request.status != XRCpuImage.AsyncConversionStatus.Ready)
            {
                Debug.LogErrorFormat("LocalizeUtility: Request failed with status {0}", request.status);
                request.Dispose();
                onComplete?.Invoke(null);
                yield break;
            }

            var rawData = request.GetData<byte>();
            yield return null;

            var texture = new Texture2D(
                request.conversionParams.outputDimensions.x,
                request.conversionParams.outputDimensions.y,
                request.conversionParams.outputFormat,
                false
            );
            texture.LoadRawTextureData(rawData);
            yield return null;
            texture.Apply();

            request.Dispose();
            yield return null;

            byte[] jpegBuffer = texture.EncodeToJPG(JPEGQuality);
            Destroy(texture);

            // 🔴 确保成功时也调用回调
            onComplete?.Invoke(jpegBuffer);
        }

        // 二维码模式处理
        private IEnumerator HandleQRCodeMode(LocalizeCandidate candidate)
        {
            if (cropW <= 0 || cropH <= 0)
            {
                Debug.LogError($"Invalid crop dimensions: {cropW}x{cropH}");
                yield break;
            }

            if (originalIntrinsics.resolution[0] <= 0 || originalIntrinsics.resolution[1] <= 0)
            {
                Debug.LogError("Invalid original intrinsics resolution");
                yield break;
            }

            DateTime timestart_Texture = DateTime.Now;

            XRCpuImage.ConversionParams conversionParams = new XRCpuImage.ConversionParams
            {
                inputRect = new RectInt(0, 0, originalIntrinsics.resolution[0], originalIntrinsics.resolution[1]),
                outputDimensions = new Vector2Int(originalIntrinsics.resolution[0], originalIntrinsics.resolution[1]),
                outputFormat = TextureFormat.RGB24,
                transformation = XRCpuImage.Transformation.MirrorX
            };

            var request = candidate.xrCpuImage.ConvertAsync(conversionParams);

            while (!request.status.IsDone())
            {
                yield return null;
            }

            if (request.status != XRCpuImage.AsyncConversionStatus.Ready)
            {
                Debug.LogErrorFormat("LocalizeUtility: Request failed with status {0}", request.status);
                request.Dispose();
                yield break;
            }

            var rawData = request.GetData<byte>();
            yield return null;

            var texture = new Texture2D(
                request.conversionParams.outputDimensions.x,
                request.conversionParams.outputDimensions.y,
                request.conversionParams.outputFormat,
                false
            );
            texture.LoadRawTextureData(rawData);
            yield return null;
            texture.Apply();

            request.Dispose();
            yield return null;

            var textureData = texture.GetRawTextureData();
            var width = originalIntrinsics.resolution[0];
            var height = originalIntrinsics.resolution[1];
            var isBarCodeDecodeFinished = false;
            Result decodeResult = null;

            yield return null;

            var threadBarCode = new Thread(() =>
            {
                try
                {
                    decodeResult = barCodeReader.Decode(textureData, width, height, RGBLuminanceSource.BitmapFormat.RGB24);
                }
                catch (Exception e)
                {
                    Debug.LogError($"QRCode decode error: {e.Message}");
                }
                isBarCodeDecodeFinished = true;
            });
            threadBarCode.Start();

            while (!isBarCodeDecodeFinished)
            {
                yield return new WaitForSeconds(0.05f);
            }

            bool validQRCodeDetected = false;
            if (decodeResult != null && decodeResult.BarcodeFormat == BarcodeFormat.QR_CODE && decodeResult.ResultPoints != null && decodeResult.ResultPoints.Length == 4)
            {
                validQRCodeDetected = true;
            }

            if (validQRCodeDetected)
            {
                var priorPosition = candidate.position;
                var priorRotation = candidate.rotation;
                priorPosition.y = -priorPosition.y;
                priorRotation.y = -priorRotation.y;
                priorRotation.w = -priorRotation.w;

                Vector2[] coordinates = new Vector2[4];
                for (var i = 0; i < decodeResult.ResultPoints.Length; ++i)
                {
                    coordinates[i].x = (float)decodeResult.ResultPoints[i].X;
                    coordinates[i].y = (float)originalIntrinsics.resolution[1] - 1.0f - (float)decodeResult.ResultPoints[i].Y;
                }

                AppFacade.GetInstance().dispatchEvent(
                    ModuleEventType.SEND_QRCODE_VPS_REQUEST,
                    new QRCodeVPSRequestEvent
                    {
                        requestInfo = new VPSRequestInfo
                        {
                            timestamp = candidate.timestampMs,
                            focalLength = originalIntrinsics.focalLength,
                            resolution = originalIntrinsics.resolution,
                            principalPoint = originalIntrinsics.principalPoint,
                            unityPosition = candidate.position,
                            unityRotation = candidate.rotation,
                            priorPosition = priorPosition,
                            priorRotation = priorRotation,
                            deviceOrientation = candidate.deviceOrientation,
                            gnss = candidate.gnss,
                            compass = candidate.compass
                        },
                        qrcodeInfo = new QRCodeInfo
                        {
                            text = decodeResult.Text,
                            coordinates = coordinates
                        }
                    }
                );
            }

            Destroy(texture);
        }
    }
}