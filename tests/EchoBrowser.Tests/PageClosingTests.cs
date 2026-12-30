using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests;

public class PageClosingTests
{
    /// <summary>
    /// Echo meldet einen privaten Handler des SDK ab. Heißt er nach einem Update anders, beendete jede Seite mit
    /// window.close() wieder den ganzen Browser – dann hier zuerst merken.
    /// </summary>
    [Fact]
    public void HandlerOfTheSdk_StillExists()
    {
        Exception? error = null;
        bool isFound = false;
        var thread = new Thread(() =>
        {
            try { isFound = PageClosing.FindHandler(new Microsoft.Web.WebView2.Wpf.WebView2()) != null; }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(error);
        Assert.True(isFound);
    }
}
