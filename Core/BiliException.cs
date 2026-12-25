namespace BiliAwA.Core;

/// <summary>Raised for any Bilibili API failure. <see cref="Code"/> carries the upstream code (0 for transport errors).</summary>
public class BiliException : Exception
{
    public int Code { get; }

    public BiliException(int code, string message) : base(message) => Code = code;

    public BiliException(int code, string message, Exception? inner) : base(message, inner) => Code = code;

    internal static BiliException FromEnvelope(int code, string message)
    {
        var msg = code switch
        {
            -352 => "请求被B站风控拦截，请稍后重试或先在浏览器完成验证（-352）",
            -412 => "请求过于频繁，已触发B站风控，请稍后再试（-412）",
            -101 => "账号未登录",
            -400 => "请求参数错误（-400）",
            -403 => "没有访问权限（-403）",
            -404 => "内容不存在或已被删除（-404）",
            36701 => "弹幕内容包含违禁信息（36701）",
            36702 => "弹幕长度超过限制（36702）",
            36703 => "发送过于频繁，请稍后再试（36703）",
            36705 => "账号等级不足，暂时无法发送弹幕（36705）",
            36706 => "账号等级不足，暂时无法发送底部弹幕（36706）",
            36707 => "账号等级不足，暂时无法发送顶部弹幕（36707）",
            36708 => "账号等级不足，暂时无法发送彩色弹幕（36708）",
            36711 => "该视频暂时禁止发送弹幕（36711）",
            36712 => "账号等级不足，暂时无法发送弹幕（36712）",
            36714 => "弹幕发送时间无效（36714）",
            36715 => "今日弹幕发送数量已达上限（36715）",
            _ => string.Empty,
        };

        if (msg.Length == 0) msg = $"接口请求失败（{code}）";
        if (!string.IsNullOrWhiteSpace(message) && message != "0") msg = $"{msg}：{message}";
        return new BiliException(code, msg);
    }
}
