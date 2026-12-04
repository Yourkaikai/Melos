using AFMediaBar.Classes.Services.QQMusic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// zzc 签名实现的测试。向量由同一算法的参考实现（Python 移植源）算出后钉死：
/// 这个签名是写通道的唯一门票——错一个字符，服务器就用 80105 拒掉且没有提示，只能靠向量钉死。
/// Tests for the zzc signature. The vectors were computed by the reference implementation the C# port came from and pinned here:
/// this signature is the write channel's only ticket — one wrong character and the server answers 80105 with no hint, so the
/// vectors are the only honest guard.
/// </summary>
[TestClass]
public sealed class QQMusicRequestSignerTests
{
    [TestMethod]
    public void ZzcSign_ReferenceVectors()
    {
        Assert.AreEqual("zzcf0e03e5gx4qeiq5cfgdyqwu7sdqfsb5fro3aa45053", QQMusicRequestSigner.ZzcSign(""));
        Assert.AreEqual("zzc3aeb15c8g08cxbjovqteliiq9ebaheowma1999c1cf", QQMusicRequestSigner.ZzcSign("test"));
        Assert.AreEqual("zzc7746109xq501htmv4ipz7c8owlxfpihjm1fd695c7", QQMusicRequestSigner.ZzcSign("{\"a\":1}"));
    }
}
