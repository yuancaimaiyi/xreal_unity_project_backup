using System;
using UnityEngine;

namespace VPSLocalize
{
    /// <summary>
    /// Stereo (双目) VPS 请求参数。
    /// body frame 定义为左目，服务端 pose 结果 = 左目 world pose。
    /// rightToLeftPosition/Rotation = T_rightcam_leftcam（右目在左目坐标系下的位姿），
    /// 对应服务端 StereoLocalizeRequestData 的 rightToLeftPosition/Rotation 字段。
    /// 坐标系：unity* 保持 Unity 左手；prior*/rightToLeft* 为右手 (SLAM) 坐标系。
    /// </summary>
    [Serializable]
    public class StereoVPSRequestInfo
    {
        public long timestamp;

        // Left eye intrinsics
        public Vector2 focalLength_left;
        public Vector2Int resolution_left;
        public Vector2 principalPoint_left;

        // Right eye intrinsics
        public Vector2 focalLength_right;
        public Vector2Int resolution_right;
        public Vector2 principalPoint_right;

        // 左目 (= body) 的 Unity 侧 pose（给服务端做记录/debug，Unity 左手）
        public Vector3 unityPosition;
        public Quaternion unityRotation;

        // 左目 SLAM pose（右手系，服务端 gravity 用）
        public Vector3 priorPosition;
        public Quaternion priorRotation;

        // Rig 外参：T_rightcam_leftcam，右手系
        // 语义（和服务端 rightToLeftPosition/Rotation schema 对齐）：
        //   把左目坐标系的点搬到右目坐标系的 frame-to-frame 变换
        //   pt_rightcam = T_rightcam_leftcam · pt_leftcam
        //   对 ~62mm 基线左右目: position.x ≈ -0.062（不是 +0.062；光心位置是 +0.062，坐标系变换的平移是相反数）
        public Vector3 rightToLeftPosition;
        public Quaternion rightToLeftRotation;

        public DeviceOrientation deviceOrientation;
        public GnssData gnss;
        public CompassData compass;
        public int trackingState;
        // VPS 定位模式: "normal" | "super"; 冷启动恒走 super
        public string mode = "normal";

        public override string ToString()
        {
            return "StereoVPSRequestInfo{" +
                   "ts=" + timestamp +
                   ", fl_L=" + focalLength_left + ", fl_R=" + focalLength_right +
                   ", pp_L=" + principalPoint_left + ", pp_R=" + principalPoint_right +
                   ", res_L=" + resolution_left + ", res_R=" + resolution_right +
                   ", r2l_pos=" + rightToLeftPosition + ", r2l_rot=" + rightToLeftRotation +
                   ", pripos=" + priorPosition + ", prirot=" + priorRotation +
                   ", trackingState=" + trackingState + "}";
        }
    }

    [Serializable]
    public class StereoVPSRequestEvent
    {
        public StereoVPSRequestInfo requestInfo;
        public byte[] imageLeft;
        public byte[] imageRight;
    }
}
