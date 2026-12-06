using QuickShot.Core;
using QuickShot.Services;

namespace QuickShot.Tests;

public class UploadParsingTests
{
    [Fact]
    public void Litterbox_Success()
    {
        var r = UploadService.ParseLitterbox(200, "https://litter.catbox.moe/abc123.png\n");
        Assert.True(r.Success);
        Assert.Equal("https://litter.catbox.moe/abc123.png", r.Url);
        Assert.Null(r.Error);
    }

    [Theory]
    [InlineData(200, "No file uploaded.")]
    [InlineData(200, "")]
    [InlineData(200, "http://litter.catbox.moe/abc.png")] // not https
    [InlineData(200, "<html><body>error page</body></html>")]
    public void Litterbox_ErrorBodies_Fail(int status, string body)
    {
        var r = UploadService.ParseLitterbox(status, body);
        Assert.False(r.Success);
        Assert.Null(r.Url);
        Assert.Contains("HTTP 200", r.Error);
    }

    [Fact]
    public void Litterbox_HttpError_IncludesStatusAndSnippet()
    {
        var body = "Server overloaded " + new string('z', 500);
        var r = UploadService.ParseLitterbox(503, body);
        Assert.False(r.Success);
        Assert.Contains("HTTP 503", r.Error);
        Assert.Contains("Server overloaded", r.Error);
        Assert.True(r.Error!.Length < 320, "body snippet should be capped at 200 chars");
    }

    [Fact]
    public void TmpFiles_Success_ConvertsToDirectLink()
    {
        const string body = """{"status":"success","data":{"url":"http://tmpfiles.org/12345/QuickShot_2024.png"}}""";
        var r = UploadService.ParseTmpFiles(200, body);
        Assert.True(r.Success, r.Error);
        Assert.Equal("https://tmpfiles.org/dl/12345/QuickShot_2024.png", r.Url);
    }

    [Fact]
    public void TmpFiles_AlreadyDirectHttpsLink_IsKept()
    {
        Assert.Equal("https://tmpfiles.org/dl/9/a.png", UploadService.ToTmpFilesDirectLink("https://tmpfiles.org/dl/9/a.png"));
    }

    [Theory]
    [InlineData(200, """{"status":"error","message":"File too big"}""")]
    [InlineData(200, """{"status":"success","data":{}}""")]
    [InlineData(200, """{"status":"success","data":{"url":"https://evil.example/1/a.png"}}""")]
    [InlineData(200, "not json at all")]
    [InlineData(200, "")]
    [InlineData(422, """{"message":"The file field is required.","errors":{"file":["required"]}}""")]
    public void TmpFiles_ErrorBodies_Fail(int status, string body)
    {
        var r = UploadService.ParseTmpFiles(status, body);
        Assert.False(r.Success);
        Assert.Null(r.Url);
        Assert.Contains($"HTTP {status}", r.Error);
    }

    [Fact]
    public void ZeroXZero_Success()
    {
        var r = UploadService.ParseZeroXZero(200, "https://0x0.st/Hk3j.png\n");
        Assert.True(r.Success);
        Assert.Equal("https://0x0.st/Hk3j.png", r.Url);
    }

    [Theory]
    [InlineData(403, "Your host is banned.")]
    [InlineData(413, "Request Entity Too Large")]
    [InlineData(200, "Segmentation fault")]
    [InlineData(200, "https://0x0.st/a.png\nhttps://0x0.st/b.png")]
    public void ZeroXZero_ErrorBodies_Fail(int status, string body)
    {
        var r = UploadService.ParseZeroXZero(status, body);
        Assert.False(r.Success);
        Assert.Contains($"HTTP {status}", r.Error);
    }

    [Fact]
    public void Parse_DispatchesByProvider()
    {
        Assert.True(UploadService.Parse(UploadProviderKind.Litterbox, 200, "https://litter.catbox.moe/a.png").Success);
        Assert.True(UploadService.Parse(UploadProviderKind.ZeroXZero, 200, "https://0x0.st/a.png").Success);
        Assert.True(UploadService.Parse(UploadProviderKind.TmpFiles, 200,
            """{"status":"success","data":{"url":"https://tmpfiles.org/1/a.png"}}""").Success);
    }

    [Fact]
    public void DisplayNames()
    {
        Assert.Equal("Litterbox (expires in 72h)", UploadService.DisplayNameFor(UploadProviderKind.Litterbox, "72h"));
        Assert.Equal("tmpfiles.org (expires in ~60 min)", UploadService.DisplayNameFor(UploadProviderKind.TmpFiles, "1h"));
        Assert.Equal("0x0.st (expiry depends on size)", UploadService.DisplayNameFor(UploadProviderKind.ZeroXZero, "1h"));
    }

    [Fact]
    public async Task BuildContent_Litterbox_HasExpectedFields()
    {
        using var content = UploadService.BuildContent(UploadProviderKind.Litterbox, "1h", [1, 2, 3], "a.png", ".png");
        var text = await content.ReadAsStringAsync();
        Assert.Contains("name=reqtype", text);
        Assert.Contains("fileupload", text);
        Assert.Contains("name=time", text);
        Assert.Contains("1h", text);
        Assert.Contains("name=fileToUpload; filename=a.png", text);
        Assert.Contains("image/png", text);
    }

    [Fact]
    public async Task BuildContent_FileField_ForOthers()
    {
        using var content = UploadService.BuildContent(UploadProviderKind.TmpFiles, null, [1], "b.jpg", ".jpg");
        var text = await content.ReadAsStringAsync();
        Assert.Contains("name=file; filename=b.jpg", text);
        Assert.Contains("image/jpeg", text);
    }
}

public class UploadSnippetTests
{
    [Fact]
    public void Snippet_HtmlErrorPage_UsesTitleAndVisibleText()
    {
        const string body = "<!doctype html><html><head><title>403 | Forbidden</title><style>body{color:red}</style></head>" +
                            "<body><h1>Forbidden</h1><p>Access&nbsp;denied</p><script>var x=1;</script></body></html>";
        var s = UploadService.Snippet(body);
        Assert.StartsWith("403 | Forbidden:", s);
        Assert.Contains("Access", s);
        Assert.DoesNotContain("color:red", s);
        Assert.DoesNotContain("var x", s);
        Assert.DoesNotContain("<", s);
    }

    [Fact]
    public void Snippet_PlainText_IsSingleLineAndCapped()
    {
        Assert.Equal("a b c", UploadService.Snippet("a\r\nb\tc"));
        Assert.Equal("(empty response)", UploadService.Snippet("  "));
        Assert.Equal(201, UploadService.Snippet(new string('x', 1000)).Length);
    }
}
