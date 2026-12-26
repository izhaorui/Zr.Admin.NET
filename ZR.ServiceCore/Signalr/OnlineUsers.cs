namespace ZR.ServiceCore.Signalr
{
    using ZR.Infrastructure.Helper;

    public class OnlineUsers
    {
        /// <summary>
        /// 客户端连接Id
        /// </summary>
        public string ConnnectionId { get; set; }
        /// <summary>
        /// 用户id
        /// </summary>
        public long Userid { get; set; }
        public string Name { get; set; }
        public DateTime LoginTime { get; set; }
        public string UserIP { get; set; }
        /// <summary>
        /// 登录地点
        /// </summary>
        public string Location { get; set; }

        /// <summary>
        /// 判断用户唯一
        /// </summary>
        public string Uuid { get; set; }
        /// <summary>
        /// 浏览器
        /// </summary>
        public string Browser { get; set; }
        /// <summary>
        /// 平台
        /// </summary>
        public string Platform { get; set; } = string.Empty;
        /// <summary>
        /// 在线时长
        /// </summary>
        public double OnlineTime
        {
            get
            {
                var ts = DateTime.Now - LoginTime;
                return Math.Round(ts.TotalMinutes, 2);
            }
        }
        /// <summary>
        /// 今日在线时长
        /// </summary>
        public double TodayOnlineTime { get; set; }
        /// <summary>
        /// 在线设备数
        /// </summary>
        public int ClientNum { get; set; }
        /// <summary>
        /// 客户端id
        /// </summary>
        public string ClientId { get; set; }
        /// <summary>
        /// 租户标识（多租户模式下区分不同租户的在线用户）
        /// </summary>
        public string TenantId { get; set; }
        /// <summary>
        /// 
        /// </summary>
        public OnlineUsers()
        {
        }
        public OnlineUsers(string clientid, string name, long userid, string userip, string browser)
        {
            ConnnectionId = clientid;
            Name = name;
            LoginTime = DateTime.Now;
            Userid = userid;
            UserIP = userip;
            Browser = browser;
        }

        /// <summary>
        /// 生成脱敏后的在线用户视图，含真实IP权限时保留完整IP
        /// </summary>
        /// <param name="hasRealIpPerm"></param>
        /// <returns></returns>
        public OnlineUsers ToSafeView(bool hasRealIpPerm)
        {
            return new OnlineUsers
            {
                ConnnectionId = ConnnectionId,
                Userid = Userid,
                Name = Name,
                LoginTime = LoginTime,
                UserIP = hasRealIpPerm ? UserIP : MaskUtil.MaskIp(UserIP),
                Location = Location,
                Uuid = MaskUtil.MaskDeviceId(Uuid),
                Browser = Browser,
                Platform = Platform,
                TodayOnlineTime = TodayOnlineTime,
                ClientNum = ClientNum,
                ClientId = MaskUtil.MaskDeviceId(ClientId),
                TenantId = TenantId
            };
        }
    }
}
