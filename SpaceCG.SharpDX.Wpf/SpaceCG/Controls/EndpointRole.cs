namespace SpaceCG.Controls
{
    /// <summary>
    /// 设备角色 (Role)：决定“用哪个默认设备”
    /// </summary>
    public enum EndpointRole
    {
        /// <summary>
        /// 控制台/游戏。用于游戏、系统通知音、语音命令。
        /// </summary>
        eConsole = 0,
        /// <summary>
        /// 多媒体。用于音乐、电影、旁白、现场录音。
        /// </summary>
        eMultimedia = 1,
        /// <summary>
        /// 通信。用于语音通话、VoIP、聊天。
        /// </summary>
        eCommunications = 2
    }

}
