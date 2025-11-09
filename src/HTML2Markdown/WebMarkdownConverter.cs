using System;
using System.Globalization;
using System.Linq;
using System.Text;
using HtmlAgilityPack;
using HtmlAgilityPack.CssSelectors.NetCore;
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
            UnknownTags = Config.UnknownTagsOption.Bypass,
            CleanupUnnecessarySpaces = true,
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
    private string CleanHtml(string html, string? selector)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        // 例如移除 scripts 與 styles
        foreach (var script in doc.DocumentNode.SelectNodes("//script|//style|//input|//select") ?? Enumerable.Empty<HtmlNode>())
        {
            script.Remove();
        }

        foreach (var heading in doc.DocumentNode.SelectNodes("//h1|//h2|//h3|//h4|//h5|//h6") ?? Enumerable.Empty<HtmlNode>())
        {
            heading.InnerHtml = heading.InnerHtml.Trim();
        }

        // Remove all the spaces between tags
        doc.DocumentNode.InnerHtml = System.Text.RegularExpressions.Regex.Replace(doc.DocumentNode.InnerHtml, @">\s+<", "> <");

        if (!string.IsNullOrWhiteSpace(selector))
        {
            var matches = doc.DocumentNode.QuerySelectorAll(selector).ToList();
            if (matches.Count == 0)
            {
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "No elements matched selector '{0}'.", selector));
            }

            if (matches.Count == 1)
            {
                return matches[0].InnerHtml;
            }

            var builder = new StringBuilder();
            foreach (var node in matches)
            {
                builder.AppendLine(node.InnerHtml);
            }

            return builder.ToString();
        }

        // 取body內核心內容，或全頁html自己決定
        var body = doc.DocumentNode.SelectSingleNode("//body");
        return body?.InnerHtml ?? html;
    }

    // 將HTML轉換成Markdown格式
    public string ConvertHtmlToMarkdown(string html, string? selector = null)
    {
        var cleanedHtml = CleanHtml(html, selector);
        var markdown = _markdownConverter.Convert(cleanedHtml);
        return markdown;
    }

    // 一個便利函式，完成下載與轉換
    public async Task<string> DownloadAndConvertAsync(string url, string? selector = null)
    {
        var html = await DownloadPageAsync(url);
        var markdown = ConvertHtmlToMarkdown(html, selector);
        return markdown;
    }
}
