using System.Net;
using Aurelia.App.Drive;
using Xunit;

namespace Aurelia.Tests;

public sealed class PickerCallbackTests
{
    [Theory]
    [InlineData("error=access_denied")]
    [InlineData("code=sample-code")]
    public async Task CompletingWithoutFilesLeavesNothingToImport(string query)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var (server, redirect, result) = await PickerCallback.StartAsync("sample-state", chooseFiles: true, timeout.Token);
        await using var callback = server;
        using var browser = new HttpClient(new SocketsHttpHandler { UseProxy = false });

        using var response = await browser.GetAsync(new UriBuilder(redirect)
        {
            Query = "state=sample-state&" + query
        }.Uri, timeout.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(await result.WaitAsync(timeout.Token));
    }

    [Fact]
    public async Task CallbackRequiresTheStateAndReturnsEachSelectedFileOnce()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var (server, redirect, result) = await PickerCallback.StartAsync("sample-state", chooseFiles: true, timeout.Token);
        await using var callback = server;
        using var browser = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        const string selection = "&code=sample-code&picked_file_ids=file_1,file-2,file_1";

        using var unrelated = await browser.GetAsync(new UriBuilder(redirect) { Query = "state=other" + selection }.Uri,
            timeout.Token);

        Assert.Equal(HttpStatusCode.BadRequest, unrelated.StatusCode);
        Assert.False(result.IsCompleted);

        using var selected = await browser.GetAsync(new UriBuilder(redirect) { Query = "state=sample-state" + selection }.Uri,
            timeout.Token);
        var accepted = await result.WaitAsync(timeout.Token);

        Assert.Equal(HttpStatusCode.OK, selected.StatusCode);
        Assert.Equal("sample-code", accepted?.Code);
        Assert.Equal(["file_1", "file-2"], accepted?.FileIds);
    }
}
