using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using McMaster.Extensions.CommandLineUtils;

internal static class Program
{
	private static readonly HttpClient HeadHttpClient = new();

	public static async Task<int> Main(string[] args)
	{
		var app = new CommandLineApplication
		{
			Name = "HTML2Markdown",
			Description = "Convert local HTML files or remote HTTP/HTTPS pages to Markdown."
		};

		app.HelpOption("-h|--help");

		var inputOption = app.Option<string>(
				"-i|--input <PATH_OR_URL>",
				"Local HTML file path or HTTP/HTTPS URL to convert.",
				CommandOptionType.SingleValue)
			.IsRequired();

		var outputOption = app.Option<string>(
			"-o|--output <PATH>",
			"Markdown output file path. Required for .htm/.html/.md inputs and URLs without an extension.",
			CommandOptionType.SingleValue);

		var forceOption = app.Option(
			"-f|--force",
			"Overwrite the output file when it already exists (self-overwrite is never allowed).",
			CommandOptionType.NoValue);

		var verboseOption = app.Option(
			"-v|--verbose",
			"Enable verbose logging (includes resolved paths and content-length where available).",
			CommandOptionType.NoValue);

		var selectorOption = app.Option<string>(
			"-s|--selector <CSS_SELECTOR>",
			"CSS 選擇器，用於指定要擷取並轉換的 HTML 元素。",
			CommandOptionType.SingleValue);

		app.OnExecuteAsync(async token =>
		{
			var inputValue = inputOption.Value() ?? string.Empty;
			var outputValue = outputOption.Value();
			var verbose = verboseOption.HasValue();
			var force = forceOption.HasValue();
			var selectorRaw = selectorOption.Value();
			var selector = string.IsNullOrWhiteSpace(selectorRaw) ? null : selectorRaw;

			try
			{
				var inputResolution = ResolveInput(inputValue);
				if (!inputResolution.IsSuccess)
				{
					ReportError(inputResolution.ErrorMessage ?? "Unknown input resolution error.");
					return 1;
				}

				var resolvedInput = inputResolution.Result!;

				if (verbose)
				{
					if (resolvedInput.IsRemote)
					{
						LogVerbose($"Resolved input (remote): {resolvedInput.RemoteUri}");
					}
					else
					{
						LogVerbose($"Resolved input (local): {resolvedInput.LocalPath}");
					}
				}

				var requiresExplicitOutput = RequiresExplicitOutput(resolvedInput);
				if (requiresExplicitOutput && string.IsNullOrWhiteSpace(outputValue))
				{
					ReportError("The -o|--output option is required for inputs ending with .htm, .html, .md, or for URLs without an extension.");
					return 1;
				}

				if (verbose && !string.IsNullOrWhiteSpace(selector))
				{
					LogVerbose($"Using selector: {selector}");
				}

				string outputPath;
				try
				{
					outputPath = ResolveOutputPath(outputValue, resolvedInput);
				}
				catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
				{
					ReportError($"Invalid output path: {ex.Message}");
					return 1;
				}

				if (!resolvedInput.IsRemote && PathsEqual(resolvedInput.LocalPath!, outputPath))
				{
					ReportError("The output path cannot be the same as the input path.");
					return 1;
				}

				if (File.Exists(outputPath) && !force)
				{
					ReportError("The output file already exists. Use -f|--force to overwrite it.");
					return 1;
				}

				if (verbose)
				{
					LogVerbose($"Resolved output: {outputPath}");
				}

				var outputDirectory = Path.GetDirectoryName(outputPath);
				if (!string.IsNullOrEmpty(outputDirectory))
				{
					Directory.CreateDirectory(outputDirectory);
				}

				var converter = new WebMarkdownConverter();
				string markdown;

				if (resolvedInput.IsRemote)
				{
					var uri = resolvedInput.RemoteUri!;

					if (verbose)
					{
						await LogContentLengthAsync(uri, token).ConfigureAwait(false);
						LogVerbose($"Starting download: {uri}");
					}

					markdown = await converter.DownloadAndConvertAsync(uri.ToString(), selector).ConfigureAwait(false);

					if (verbose)
					{
						LogVerbose($"Completed download: {uri}");
					}
				}
				else
				{
					var localPath = resolvedInput.LocalPath!;

					if (!File.Exists(localPath))
					{
						ReportError($"The input file was not found: {localPath}");
						return 1;
					}

					if (verbose)
					{
						LogVerbose($"Reading local file: {localPath}");
					}

					var html = await File.ReadAllTextAsync(localPath, token).ConfigureAwait(false);

					if (verbose)
					{
						LogVerbose("Converting HTML to Markdown.");
					}

					markdown = converter.ConvertHtmlToMarkdown(html, selector);
				}

				if (File.Exists(outputPath) && force && verbose)
				{
					LogVerbose($"Overwriting existing file: {outputPath}");
				}

				if (verbose)
				{
					LogVerbose($"Writing Markdown to: {outputPath}");
				}

				await File.WriteAllTextAsync(outputPath, markdown, token).ConfigureAwait(false);

				Console.WriteLine($"Markdown saved to {outputPath}");
				return 0;
			}
			catch (OperationCanceledException)
			{
				ReportError("Operation cancelled.");
				return 1;
			}
			catch (HttpRequestException ex)
			{
				PrintFailure("Failed to download HTML", ex, verbose);
				return 1;
			}
			catch (IOException ex)
			{
				PrintFailure("File system error", ex, verbose);
				return 1;
			}
			catch (Exception ex)
			{
				PrintFailure("Unexpected error", ex, verbose);
				return 1;
			}
		});

		return await app.ExecuteAsync(args).ConfigureAwait(false);
	}

	private static async Task LogContentLengthAsync(Uri uri, CancellationToken token)
	{
		try
		{
			using var request = new HttpRequestMessage(HttpMethod.Head, uri);
			using var response = await HeadHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);

			if (!response.IsSuccessStatusCode)
			{
				LogVerbose($"Content-Length: unavailable (HTTP {(int)response.StatusCode} {response.ReasonPhrase})");
				return;
			}

			var contentLength = response.Content.Headers.ContentLength;
			var message = contentLength.HasValue
				? string.Create(CultureInfo.InvariantCulture, $"Content-Length: {contentLength.Value} bytes")
				: "Content-Length: unavailable";

			LogVerbose(message);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch
		{
			LogVerbose("Content-Length: unavailable");
		}
	}

	private static string ResolveOutputPath(string? outputValue, InputDescriptor resolvedInput)
	{
		if (!string.IsNullOrWhiteSpace(outputValue))
		{
			return Path.GetFullPath(outputValue);
		}

		if (resolvedInput.IsRemote)
		{
			var candidate = GetRemoteFileStem(resolvedInput.RemoteUri!);
			return Path.Combine(Directory.GetCurrentDirectory(), candidate + ".md");
		}

		return Path.GetFullPath(Path.ChangeExtension(resolvedInput.LocalPath!, ".md"));
	}

	private static string GetRemoteFileStem(Uri uri)
	{
		var segments = uri.Segments;
		var lastSegment = segments.Length > 0 ? segments[^1] : string.Empty;
		var fileName = Uri.UnescapeDataString(lastSegment);
		if (string.IsNullOrEmpty(fileName))
		{
			fileName = "index";
		}

		var stem = Path.GetFileNameWithoutExtension(fileName);
		return string.IsNullOrEmpty(stem) ? "index" : stem;
	}

	private static bool RequiresExplicitOutput(InputDescriptor descriptor)
	{
		var extension = descriptor.InputExtension;

		if (string.Equals(extension, ".htm", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(extension, ".html", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}

		return descriptor.IsRemote && string.IsNullOrEmpty(extension);
	}

	private static ResolutionResult ResolveInput(string inputValue)
	{
		if (string.IsNullOrWhiteSpace(inputValue))
		{
			return ResolutionResult.Failure("The input value cannot be empty.");
		}

		if (Uri.TryCreate(inputValue, UriKind.Absolute, out var absoluteUri))
		{
			if (string.Equals(absoluteUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(absoluteUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
			{
				var extension = Path.GetExtension(absoluteUri.AbsolutePath);
				return ResolutionResult.Success(new InputDescriptor(true, null, absoluteUri, extension));
			}

			if (!absoluteUri.IsFile)
			{
				return ResolutionResult.Failure($"Unsupported URI scheme: {absoluteUri.Scheme}. Only HTTP or HTTPS are supported for remote inputs.");
			}
		}

		try
		{
			var fullPath = Path.GetFullPath(inputValue);
			var extension = Path.GetExtension(fullPath);
			return ResolutionResult.Success(new InputDescriptor(false, fullPath, null, extension));
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			return ResolutionResult.Failure($"Invalid input path: {ex.Message}");
		}
	}

	private static bool PathsEqual(string first, string second)
	{
		var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), comparison);
	}

	private static void PrintFailure(string heading, Exception ex, bool verbose)
	{
		ReportError($"{heading}: {ex.Message}");

		if (verbose)
		{
			if (ex.InnerException is not null)
			{
				Console.Error.WriteLine($"Cause: {ex.InnerException.GetType().Name}: {ex.InnerException.Message}");
			}
		}
	}

	private static void ReportError(string message)
	{
		Console.Error.WriteLine(message);
	}

	private static void LogVerbose(string message)
	{
		Console.WriteLine($"[verbose] {message}");
	}

	private sealed record ResolutionResult(bool IsSuccess, InputDescriptor? Result, string? ErrorMessage)
	{
		public static ResolutionResult Success(InputDescriptor result) => new(true, result, null);

		public static ResolutionResult Failure(string message) => new(false, null, message);
	}

	private sealed record InputDescriptor(bool IsRemote, string? LocalPath, Uri? RemoteUri, string? InputExtension);
}
