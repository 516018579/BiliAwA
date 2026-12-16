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
            _ => string.Empty,
        };

        if (msg.Length == 0) msg = $"接口请求失败（{code}）";
        if (!string.IsNullOrWhiteSpace(message) && message != "0") msg = $"{msg}：{message}";
        return new BiliException(code, msg);
    }
}
