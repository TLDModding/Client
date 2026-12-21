using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using TLDWorkshop.Core.Models;

namespace TLDWorkshop.Core.Api;

public sealed class WorkshopApiClient : IWorkshopApiClient
{
	private const int BufferSize = 81920;

	// The backend sends no size for a thumbnail, so this stops a wrong or hostile response from being buffered without limit.
	private const long MaxThumbnailBytes = 8 * 1024 * 1024;

	private readonly HttpClient _http;

	private readonly ITargetProvider? _targets;

	// The caller owns the HttpClient and must set its BaseAddress. Without a target provider no target is
	// sent, which makes the server answer for its default.
	public WorkshopApiClient(HttpClient http, ITargetProvider? targets = null)
	{
		_http = http;
		_targets = targets;
	}

	// The address with the target in its query string, if there is one to send.
	private string WithTarget(string path, string? target = null)
	{
		target ??= _targets?.Current;

		return target is null ? path : $"{path}?target={Uri.EscapeDataString(target)}";
	}

	public async Task<IReadOnlyList<TargetDto>> GetTargetsAsync(CancellationToken cancellationToken = default)
	{
		return await GetJsonAsync<List<TargetDto>>("api/targets", cancellationToken) ?? [];
	}

	public async Task<ManifestDto> GetManifestAsync(string? target = null, CancellationToken cancellationToken = default)
	{
		ManifestDto? manifest = await GetJsonAsync<ManifestDto>(WithTarget("api/manifest", target), cancellationToken);

		return manifest ?? throw new WorkshopApiException(HttpStatusCode.NotFound, "The manifest endpoint returned nothing.");
	}

	public Task<ModDetailsDto?> GetModAsync(string slug, CancellationToken cancellationToken = default)
	{
		return GetJsonAsync<ModDetailsDto>(WithTarget($"api/mods/{Uri.EscapeDataString(slug)}"), cancellationToken);
	}

	public Task<ModVersionsDto?> GetModVersionsAsync(string slug, string? target = null, CancellationToken cancellationToken = default)
	{
		return GetJsonAsync<ModVersionsDto>(WithTarget($"api/mods/{Uri.EscapeDataString(slug)}/versions", target), cancellationToken);
	}

	public async Task<LoaderPackageInfo?> GetLoaderPackageInfoAsync(LoaderRoot root, CancellationToken cancellationToken = default)
	{
		string url = WithTarget($"api/loader/{root.ToString().ToLowerInvariant()}");

		// A HEAD request returns the ETag and size without downloading the zip, which is what lets an unchanged package be skipped.
		using HttpRequestMessage request = new(HttpMethod.Head, url);
		using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);

		// The backend answers 404 when the active release ships no files for this root.
		if (response.StatusCode == HttpStatusCode.NotFound)
		{
			return null;
		}

		EnsureSuccess(response);

		string? hash = response.Headers.ETag?.Tag.Trim('"');
		long? size = response.Content.Headers.ContentLength;

		if (string.IsNullOrEmpty(hash) || size is null)
		{
			throw new WorkshopApiException(response.StatusCode, $"{url} did not return the ETag and Content-Length headers the client needs.");
		}

		return new LoaderPackageInfo { Root = root, Url = url, Hash = hash, Size = size.Value };
	}

	public async Task DownloadFileAsync(
		FileDto file,
		string destinationPath,
		IProgress<DownloadProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		string fullPath = Path.GetFullPath(destinationPath);

		// Writing to a temporary file means a failed or cancelled download never leaves a half-written file at the destination.
		string partialPath = fullPath + ".partial";

		Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

		try
		{
			using HttpResponseMessage response = await _http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			EnsureSuccess(response);

			using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
			long received = 0;

			await using (Stream source = await response.Content.ReadAsStreamAsync(cancellationToken))
			await using (FileStream target = new(partialPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
			{
				byte[] buffer = new byte[BufferSize];
				int read;

				while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
				{
					hasher.AppendData(buffer, 0, read);
					await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);

					received += read;
					progress?.Report(new DownloadProgress(received, file.Size));
				}
			}

			if (received != file.Size)
			{
				throw new DownloadVerificationException($"'{file.Name}' was {received} bytes but the backend reported {file.Size}.");
			}

			string actualHash = Convert.ToHexString(hasher.GetHashAndReset());

			if (!string.Equals(actualHash, file.Sha256, StringComparison.OrdinalIgnoreCase))
			{
				throw new DownloadVerificationException($"'{file.Name}' failed hash verification (expected {file.Sha256}, got {actualHash}).");
			}

			File.Move(partialPath, fullPath, overwrite: true);
		}
		catch
		{
			TryDelete(partialPath);
			throw;
		}
	}

	public async Task DownloadThumbnailAsync(ThumbnailDto thumbnail, string destinationPath, CancellationToken cancellationToken = default)
	{
		string fullPath = Path.GetFullPath(destinationPath);

		// Writing to a temporary file means a failed download never leaves a half-written image for the cache to trust.
		string partialPath = fullPath + ".partial";

		Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

		try
		{
			using HttpResponseMessage response = await _http.GetAsync(thumbnail.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			EnsureSuccess(response);

			if (response.Content.Headers.ContentLength > MaxThumbnailBytes)
			{
				throw new DownloadVerificationException($"The thumbnail at {thumbnail.Url} is larger than {MaxThumbnailBytes} bytes.");
			}

			using MemoryStream buffer = new();

			await using (Stream source = await response.Content.ReadAsStreamAsync(cancellationToken))
			{
				byte[] chunk = new byte[BufferSize];
				int read;

				while ((read = await source.ReadAsync(chunk, cancellationToken)) > 0)
				{
					if (buffer.Length + read > MaxThumbnailBytes)
					{
						throw new DownloadVerificationException($"The thumbnail at {thumbnail.Url} is larger than {MaxThumbnailBytes} bytes.");
					}

					buffer.Write(chunk, 0, read);
				}
			}

			byte[] data = buffer.ToArray();
			string actualHash = Convert.ToHexString(SHA256.HashData(data));

			if (!string.Equals(actualHash, thumbnail.Sha256, StringComparison.OrdinalIgnoreCase))
			{
				throw new DownloadVerificationException($"The thumbnail at {thumbnail.Url} failed hash verification (expected {thumbnail.Sha256}, got {actualHash}).");
			}

			await File.WriteAllBytesAsync(partialPath, data, cancellationToken);
			File.Move(partialPath, fullPath, overwrite: true);
		}
		catch
		{
			TryDelete(partialPath);
			throw;
		}
	}

	private async Task<T?> GetJsonAsync<T>(string path, CancellationToken cancellationToken)
		where T : class
	{
		using HttpResponseMessage response = await _http.GetAsync(path, cancellationToken);

		// A missing mod is an expected outcome, for example a mistyped slug in an install link, so it is not an exception.
		if (response.StatusCode == HttpStatusCode.NotFound)
		{
			return null;
		}

		EnsureSuccess(response);

		return await response.Content.ReadFromJsonAsync<T>(WorkshopJson.Options, cancellationToken);
	}

	private static void EnsureSuccess(HttpResponseMessage response)
	{
		if (!response.IsSuccessStatusCode)
		{
			throw new WorkshopApiException(
				response.StatusCode,
				$"{response.RequestMessage?.RequestUri} returned {(int)response.StatusCode} {response.ReasonPhrase}.");
		}
	}

	private static void TryDelete(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch (IOException)
		{
			// Nothing useful to do, and it must not hide the original exception.
		}
	}
}
