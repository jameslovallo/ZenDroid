using ZenDroid.Services;

var tabs = ChromeTabService.ParseTabs("""
    [
      {"id":"first","type":"page","title":"Example title","url":"https://example.com/","faviconUrl":"https://example.com/favicon.ico"},
      {"id":"worker","type":"service_worker","title":"Worker","url":"https://example.com/"},
      {"id":"second","type":"page","title":"","url":"chrome://newtab/"},
      {"type":"page","title":"Missing id","url":"https://example.com/"}
    ]
    """);

if (tabs.Count != 2 || tabs[0] != new ChromeTab("first", "Example title", "https://example.com/", "https://example.com/favicon.ico") ||
    tabs[1] != new ChromeTab("second", "chrome://newtab/", "chrome://newtab/", null))
    throw new Exception("Chrome tab metadata was not parsed correctly.");

var pageTabs = ChromeTabService.ParseTabs("""
    [
      {"id":"first-page","type":"page","title":"Example title","url":"https://example.com/","faviconUrl":"https://example.com/favicon.ico"},
      {"id":"second-page","type":"page","title":"Other tab","url":"https://other.example/"}
    ]
    """);
var targetTabs = ChromeTabService.ParseTargetTabs("""
    {
      "result": {
        "targetInfos": [
          "malformed target",
          {"targetId":"second-tab","type":"tab","title":"Other tab","url":"https://other.example/","embedderData":{"tabStripIndex":1,"tabActive":false}},
          {"targetId":"first-tab","type":"tab","title":"Example title","url":"https://example.com/","embedderData":{"tabStripIndex":0,"tabActive":true}},
          {"targetId":"worker","type":"service_worker","title":"Worker","url":"https://example.com/"}
        ]
      }
    }
    """, pageTabs);
if (targetTabs.Count != 2 || targetTabs[0] != new ChromeTab("first-tab", "Example title", "https://example.com/", "https://example.com/favicon.ico", true, 0) ||
    targetTabs[1] != new ChromeTab("second-tab", "Other tab", "https://other.example/", null, false, 1))
    throw new Exception("Chrome's active tab metadata was not parsed or sorted correctly.");

if (!ChromeTabService.SupportsActiveTabMetadata("{\"Browser\":\"Chrome/150.0.7848.0\"}") ||
    ChromeTabService.SupportsActiveTabMetadata("{\"Browser\":\"Chrome/149.0.7827.2\"}"))
    throw new Exception("Chrome's active-tab metadata support was not version-gated correctly.");

if (ChromeTabService.ParseForwardedPort("45678\r\n") != 45678)
    throw new Exception("ADB's forwarded port was not parsed correctly.");

var webSocketUri = ChromeTabService.GetBrowserWebSocketUri(
    "{\"webSocketDebuggerUrl\":\"ws://localhost:9222/devtools/browser/session\"}", 45678);
if (webSocketUri.Host != "127.0.0.1" || webSocketUri.Port != 45678 || webSocketUri.AbsolutePath != "/devtools/browser/session")
    throw new Exception("Chrome's WebSocket URL was not mapped to ADB's forwarded port.");

try
{
    ChromeTabService.ParseForwardedPort("not-a-port");
    throw new Exception("An invalid forwarded port was accepted.");
}
catch (InvalidDataException)
{
}

Console.WriteLine("Chrome tab parsing passed.");