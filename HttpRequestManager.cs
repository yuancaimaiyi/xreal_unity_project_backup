using UnityEngine;
using UnityEngine.Networking;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System;
using LitJson;
using KleinEngine;
using Unity.XR.XREAL;
using Unity.XR.XREAL.Enterprise;
using System.Runtime.InteropServices;

/// <summary>
/// HTTP 请求管理类 - 所有网络配置集中管理
/// 包含：认证信息、地图名称、设备UUID等
/// 纯脚本单例，不创建场景物体
/// </summary>
public class HttpRequestManager : MonoBehaviour
{
    private static HttpRequestManager _instance;

    /// <summary>
    /// 纯脚本单例，不创建场景物体
    /// </summary>
    public static HttpRequestManager Instance
    {
        get
        {
            if (_instance != null)
                return _instance;

            _instance = FindObjectOfType<HttpRequestManager>();

            if (_instance == null)
            {
                Debug.LogError("HttpRequestManager instance not found in scene! Please add the component to a GameObject.");
            }

            return _instance;
        }
    }
    //[SerializeField] private string defaultApiUrl = "http://vpsservice.cpolar.top/wayzoom/v1.2/vps/single";

    // ==================== 所有网络配置集中在这里 ====================
    [Header("网络配置")]
    [SerializeField] private string defaultApiUrl = "https://vps.zybervision.cn/wayzoom/v1.2/vps/single";
    [SerializeField] private string qrcodeApiUrl = "https://vps.zybervision.cn/wayzoom/v1.2/vps/single/qrcode";
    // 新增：双目 stereo gravity VPS 端点（服务端 FastAPI route: /vps/6dof_stereo，这里按部署 base 路径拼好）
    [SerializeField] private string stereoApiUrl = "https://vps.zybervision.cn/wayzoom/v1.2/vps/stereo";
    [SerializeField] private string authToken = "Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiIzRElvV2JmTTVOZnBhdnNnTkNPN2RNSEszUVk2aUNheCJ9.5KkEADqQKL84bNv4ZqUFyBCcDU_gfkmnQcama8Avrg4";
    [SerializeField] private string cookie = "jcloud_alb_route=9d8986f7b9dec19fd5dd7f0f01569bc3";
    //[SerializeField] private string mapName = "test_glasses_vertical";  // 地图名称
    [SerializeField] private string mapName = "chengdu_0427_test";  // 地图名称


    // 🔴 直接使用 Unity 自带的设备标识
    private string uuid;

    // 回调委托
    public delegate void OnSuccess(string response);
    public delegate void OnError(string error, long responseCode);

    void Awake()
    {
        if (_instance != null && _instance != this)
        {
            Debug.LogWarning($"Duplicate HttpRequestManager found on {gameObject.name}, destroying...");
            Destroy(gameObject);
            return;
        }

        _instance = this;
        GlobalObject.CURRENT_MAP_NAME = mapName;
        // 🔴 直接使用 SystemInfo.deviceUniqueIdentifier
        uuid = SystemInfo.deviceUniqueIdentifier;

        Debug.Log($"设备UUID初始化: {uuid}");
    }

    void OnDestroy()
    {
        if (_instance == this)
        {
            _instance = null;
        }
    }

    /// <summary>
    /// 获取当前地图名称
    /// </summary>
    public string GetMapName()
    {
        return mapName;
    }

    /// <summary>
    /// 设置地图名称
    /// </summary>
    public void SetMapName(string newMapName)
    {
        if (string.IsNullOrEmpty(newMapName)) return;
        mapName = newMapName;
        Debug.Log($"地图名称已更新: {mapName}");
    }

    /// <summary>
    /// 获取设备UUID
    /// </summary>
    public string GetUUID()
    {
        return uuid;
    }

    // ==================== VPS专用请求方法 ====================

    /// <summary>
    /// 发送VPS定位请求（自动补充uuid和mapName）
    /// </summary>
    public void SendVPSRequest(VPSLocalize.VPSRequestInfo requestInfo, byte[] image,
                                OnSuccess onSuccess = null, OnError onError = null)
    {
        StartCoroutine(SendVPSRequestCoroutine(defaultApiUrl, requestInfo, image, onSuccess, onError));
    }

    /// <summary>
    /// 发送二维码VPS定位请求（自动补充uuid和mapName）
    /// </summary>
    public void SendQRCodeVPSRequest(VPSLocalize.VPSRequestInfo requestInfo,
                                      VPSLocalize.QRCodeInfo qrcodeInfo,
                                      OnSuccess onSuccess = null, OnError onError = null)
    {
        StartCoroutine(SendQRCodeVPSRequestCoroutine(qrcodeApiUrl, requestInfo, qrcodeInfo, onSuccess, onError));
    }

    /// <summary>
    /// 发送双目 stereo gravity VPS 定位请求（自动补充 uuid 和 mapName）
    /// </summary>
    public void SendStereoVPSRequest(VPSLocalize.StereoVPSRequestInfo requestInfo,
                                     byte[] imageLeft, byte[] imageRight,
                                     OnSuccess onSuccess = null, OnError onError = null)
    {
        StartCoroutine(SendStereoVPSRequestCoroutine(stereoApiUrl, requestInfo, imageLeft, imageRight, onSuccess, onError));
    }

    private IEnumerator SendStereoVPSRequestCoroutine(string url,
                                                      VPSLocalize.StereoVPSRequestInfo requestInfo,
                                                      byte[] imageLeft, byte[] imageRight,
                                                      OnSuccess onSuccess, OnError onError)
    {
        var requestData = new
        {
            mapName = this.mapName,
            timestamp = requestInfo.timestamp,
            equipmentInfo = new { uuid = this.uuid },
            deviceType = 4,
            mapOrientation = 2,
            // 左目作 body，服务端 pose 返回的也是左目 world pose
            focalLength = new { x = requestInfo.focalLength_left.x, y = requestInfo.focalLength_left.y },
            resolution = new { x = requestInfo.resolution_left.x, y = requestInfo.resolution_left.y },
            principalPoint = new { x = requestInfo.principalPoint_left.x, y = requestInfo.principalPoint_left.y },
            focalLength_left = new { x = requestInfo.focalLength_left.x, y = requestInfo.focalLength_left.y },
            resolution_left = new { x = requestInfo.resolution_left.x, y = requestInfo.resolution_left.y },
            principalPoint_left = new { x = requestInfo.principalPoint_left.x, y = requestInfo.principalPoint_left.y },
            focalLength_right = new { x = requestInfo.focalLength_right.x, y = requestInfo.focalLength_right.y },
            resolution_right = new { x = requestInfo.resolution_right.x, y = requestInfo.resolution_right.y },
            principalPoint_right = new { x = requestInfo.principalPoint_right.x, y = requestInfo.principalPoint_right.y },
            unityPosition = new { x = requestInfo.unityPosition.x, y = requestInfo.unityPosition.y, z = requestInfo.unityPosition.z },
            unityRotation = new { x = requestInfo.unityRotation.x, y = requestInfo.unityRotation.y, z = requestInfo.unityRotation.z, w = requestInfo.unityRotation.w },
            priorPosition = new { x = requestInfo.priorPosition.x, y = requestInfo.priorPosition.y, z = requestInfo.priorPosition.z },
            priorRotation = new { x = requestInfo.priorRotation.x, y = requestInfo.priorRotation.y, z = requestInfo.priorRotation.z, w = requestInfo.priorRotation.w },
            // T_rightcam_leftcam：右目在左目坐标系下的位姿，右手系
            rightToLeftPosition = new { x = requestInfo.rightToLeftPosition.x, y = requestInfo.rightToLeftPosition.y, z = requestInfo.rightToLeftPosition.z },
            rightToLeftRotation = new { x = requestInfo.rightToLeftRotation.x, y = requestInfo.rightToLeftRotation.y, z = requestInfo.rightToLeftRotation.z, w = requestInfo.rightToLeftRotation.w },
            // distortion_left/right 本次由 XREALEnterprisePlugin.UndistortImage 在客户端做完，服务端无需再处理 → 留 null
            deviceOrientation = 4,
            gnss = requestInfo.gnss,
            compass = requestInfo.compass,
            trackingState = requestInfo.trackingState,
            // VPS 定位模式 (normal/super)；LocalizeMediator 根据冷/热启动 + m_UseSuper 覆盖
            mode = string.IsNullOrEmpty(requestInfo.mode) ? "normal" : requestInfo.mode
        };

        string jsonData = JsonMapper.ToJson(requestData);
        Debug.Log($"[Stereo VPS] 发送 JSON: {jsonData}");

        var fields = new Dictionary<string, string> { { "data", jsonData } };
        yield return PostMultipartStereoCoroutine(url, fields, imageLeft, imageRight, onSuccess, onError);
    }

    private IEnumerator PostMultipartStereoCoroutine(string url,
                                                     Dictionary<string, string> formFields,
                                                     byte[] leftBytes, byte[] rightBytes,
                                                     OnSuccess onSuccess, OnError onError)
    {
        WWWForm form = new WWWForm();
        if (formFields != null)
            foreach (var field in formFields) form.AddField(field.Key, field.Value);

        if (leftBytes != null)  form.AddBinaryData("left_image",  leftBytes,  "left.jpg",  "image/jpeg");
        if (rightBytes != null) form.AddBinaryData("right_image", rightBytes, "right.jpg", "image/jpeg");

        using (UnityWebRequest request = UnityWebRequest.Post(url, form))
        {
            request.SetRequestHeader("authorization", authToken);
            request.SetRequestHeader("Cookie", cookie);
            request.timeout = 30;
            yield return request.SendWebRequest();
            HandleResponse(request, onSuccess, onError);
        }
    }

    private IEnumerator SendVPSRequestCoroutine(string url,
                                        VPSLocalize.VPSRequestInfo requestInfo,
                                        byte[] image,
                                        OnSuccess onSuccess,
                                        OnError onError)
    {
        var requestData = new
        {
            mapName = this.mapName,
            timestamp = requestInfo.timestamp,
            equipmentInfo = new { uuid = this.uuid },
            deviceType = 4,  // ✅ 新增设备类型字段
            mapOrientation = 2,//新增竖图采集地图字段  横屏地图不用这个字段 1代表横屏地图 2代表竖图采集
            focalLength = new { x = requestInfo.focalLength.x, y = requestInfo.focalLength.y },
            resolution = new { x = requestInfo.resolution.x, y = requestInfo.resolution.y },
            principalPoint = new { x = requestInfo.principalPoint.x, y = requestInfo.principalPoint.y },
            unityPosition = new { x = requestInfo.unityPosition.x, y = requestInfo.unityPosition.y, z = requestInfo.unityPosition.z },
            unityRotation = new { x = requestInfo.unityRotation.x, y = requestInfo.unityRotation.y, z = requestInfo.unityRotation.z, w = requestInfo.unityRotation.w },
            priorPosition = new { x = requestInfo.priorPosition.x, y = requestInfo.priorPosition.y, z = requestInfo.priorPosition.z },

            // ✅ 固定为 (0,0,0,1)
            //priorRotation = new { x = 0f, y = 0f, z = 0f, w = 1f },
            priorRotation = new
            {
                x = requestInfo.priorRotation.x,
                y = requestInfo.priorRotation.y,
                z = requestInfo.priorRotation.z,
                w = requestInfo.priorRotation.w
            },

            deviceOrientation = 4,
            gnss = requestInfo.gnss,
            compass = requestInfo.compass,
            trackingState = requestInfo.trackingState,
            // VPS 定位模式 (normal/super)；LocalizeMediator 根据冷/热启动 + m_UseSuper 覆盖
            mode = string.IsNullOrEmpty(requestInfo.mode) ? "normal" : requestInfo.mode
        };

        string jsonData = JsonMapper.ToJson(requestData);
        Debug.Log($"发送的JSON: {jsonData}");

        var fields = new Dictionary<string, string> { { "data", jsonData } };
        yield return PostMultipartCoroutine(url, fields, "file", image, "image.jpg", "image/jpeg", onSuccess, onError);
    }

    private IEnumerator SendQRCodeVPSRequestCoroutine(string url,
                                                        VPSLocalize.VPSRequestInfo requestInfo,
                                                        VPSLocalize.QRCodeInfo qrcodeInfo,
                                                        OnSuccess onSuccess,
                                                        OnError onError)
    {
        var requestData = new
        {
            mapName = this.mapName,
            uuid = this.uuid,
            timestamp = requestInfo.timestamp,
            focalLength = requestInfo.focalLength,
            resolution = requestInfo.resolution,
            principalPoint = requestInfo.principalPoint,
            unityPosition = requestInfo.unityPosition,
            unityRotation = requestInfo.unityRotation,
            priorPosition = requestInfo.priorPosition,
            //priorRotation = requestInfo.priorRotation,
            priorRotation = Quaternion.identity,
            //deviceOrientation = requestInfo.deviceOrientation.ToString(),
            deviceOrientation = "0",
            gnss = requestInfo.gnss,
            compass = requestInfo.compass
        };

        string jsonData = Newtonsoft.Json.JsonConvert.SerializeObject(requestData);
        string qrcodeJson = JsonUtility.ToJson(qrcodeInfo);

        var fields = new Dictionary<string, string>
        {
            { "data", jsonData },
            { "qrcode", qrcodeJson }
        };

        yield return PostMultipartCoroutine(url, fields, null, null, null, null, onSuccess, onError);
    }



    // ==================== 通用请求方法 ====================

    public void PostMultipart(string url,
                              Dictionary<string, string> formFields,
                              string fileFieldName,
                              byte[] fileBytes,
                              string fileName,
                              string mimeType,
                              OnSuccess onSuccess = null,
                              OnError onError = null)
    {
        StartCoroutine(PostMultipartCoroutine(url, formFields, fileFieldName, fileBytes, fileName, mimeType, onSuccess, onError));
    }

    private IEnumerator PostMultipartCoroutine(string url,
                                                Dictionary<string, string> formFields,
                                                string fileFieldName,
                                                byte[] fileBytes,
                                                string fileName,
                                                string mimeType,
                                                OnSuccess onSuccess,
                                                OnError onError)
    {
        WWWForm form = new WWWForm();

        if (formFields != null)
        {
            foreach (var field in formFields)
            {
                form.AddField(field.Key, field.Value);
            }
        }

        if (fileBytes != null && !string.IsNullOrEmpty(fileFieldName))
        {
            form.AddBinaryData(fileFieldName, fileBytes, fileName, mimeType);
        }

        using (UnityWebRequest request = UnityWebRequest.Post(url, form))
        {
            request.SetRequestHeader("authorization", authToken);
            request.SetRequestHeader("Cookie", cookie);
            request.timeout = 30;

            yield return request.SendWebRequest();
            HandleResponse(request, onSuccess, onError);
        }
    }

    private void HandleResponse(UnityWebRequest request, OnSuccess onSuccess, OnError onError)
    {
        if (request.result == UnityWebRequest.Result.Success)
        {
            Debug.Log($"✅ 请求成功, URL: {request.url}, 响应码: {request.responseCode}");
            onSuccess?.Invoke(request.downloadHandler.text);
        }
        else
        {
            string errorMsg = request.error;
            string responseText = request.downloadHandler?.text ?? "";

            if (!string.IsNullOrEmpty(responseText))
            {
                Debug.LogError($"❌ 请求失败, URL: {request.url}, 错误: {errorMsg}, 响应码: {request.responseCode}, 响应: {responseText}");
            }
            else
            {
                Debug.LogError($"❌ 请求失败, URL: {request.url}, 错误: {errorMsg}, 响应码: {request.responseCode}");
            }

            onError?.Invoke(errorMsg, request.responseCode);
        }
    }

    public static class HeadPoseHelper
    {
        // 坐标系转换矩阵（右手转左手，Z轴取反）
        private static readonly Matrix4x4 UnityWorld_T_GLWorld = Matrix4x4.Scale(new Vector3(1, 1, -1));

        private static ulong m_LastTimestamp = 0;
        private static Matrix4x4 m_LastPose = Matrix4x4.identity;
        private static bool m_HasLastPose = false;

        /// <summary>
        /// 获取当前头部姿态的位置和旋转（Unity 左手坐标系）
        /// </summary>
        public static bool GetCurrentHeadPose(out Vector3 position, out Quaternion rotation)
        {
            // 使用当前时间戳（毫秒）
            ulong timestamp = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return GetHeadPoseAtTime(timestamp, out position, out rotation);
        }

        /// <summary>
        /// 获取指定时间戳的头部姿态
        /// </summary>
        public static bool GetHeadPoseAtTime(ulong timestamp, out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;

            try
            {
                float[] apiPose = new float[16];
                bool success = XREALEnterprisePlugin.GetHeadPoseAtTime(timestamp, apiPose);
                if (!success)
                {
                    return false;
                }

                // 将 float[] 转换为 Matrix4x4
                Matrix4x4 glPose = MemoryMarshal.Cast<float, Matrix4x4>(apiPose)[0];

                // 转换为 Unity 左手坐标系
                Matrix4x4 unityPose = UnityWorld_T_GLWorld * glPose * UnityWorld_T_GLWorld.inverse;

                // 提取位置和旋转
                position = unityPose.GetColumn(3);
                rotation = unityPose.rotation;

                m_LastTimestamp = timestamp;
                m_LastPose = unityPose;
                m_HasLastPose = true;

                return true;
            }
            catch (Exception e)
            {
                Debug.LogError($"[HeadPoseHelper] 获取头部姿态失败: {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// 获取最近一次成功的头部姿态
        /// </summary>
        public static bool GetLastHeadPose(out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;

            if (!m_HasLastPose) return false;

            position = m_LastPose.GetColumn(3);
            rotation = m_LastPose.rotation;
            return true;
        }
    }
}
