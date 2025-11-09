using HtmlAgilityPack;
using ReverseMarkdown;

public class WebMarkdownConverter
{
    private readonly HttpClient _httpClient;
    private readonly Converter _markdownConverter;

    public WebMarkdownConverter()
    {
        _httpClient = new HttpClient();
        // 初始化 ReverseMarkdown 轉換器，設定自訂參數（非必須）
        _markdownConverter = new Converter(new Config
        {
            GithubFlavored = true,
            RemoveComments = true
        });
    }

    // 下載網頁HTML內容
    public async Task<string> DownloadPageAsync(string url)
    {
        var response = await _httpClient.GetAsync(url);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();
        return html;
    }

    // 利用HtmlAgilityPack解析並整理HTML（可視需求調整）
    private string CleanHtml(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        // 例如移除 scripts 與 styles
        foreach (var script in doc.DocumentNode.SelectNodes("//script|//style") ?? Enumerable.Empty<HtmlNode>())
        {
            script.Remove();
        }

        // 取body內核心內容，或全頁html自己決定
        var body = doc.DocumentNode.SelectSingleNode("//body");
        return body?.InnerHtml ?? html;
    }

    // 將HTML轉換成Markdown格式
    public string ConvertHtmlToMarkdown(string html)
    {
        var cleanedHtml = CleanHtml(html);
        var markdown = _markdownConverter.Convert(cleanedHtml);
        return markdown;
    }

    // 一個便利函式，完成下載與轉換
    public async Task<string> DownloadAndConvertAsync(string url)
    {
        var html = await DownloadPageAsync(url);
        var markdown = ConvertHtmlToMarkdown(html);
        return markdown;
    }
}
