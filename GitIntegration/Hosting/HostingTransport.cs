// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Translates a request that never got an answer into the <see cref="GitHostingException"/>
/// hierarchy, which is the whole failure surface a hosting caller is told to catch.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="HttpClient"/> reports a DNS, TLS, proxy or connection failure as
/// <see cref="HttpRequestException"/>, and its own <see cref="HttpClient.Timeout"/> as a
/// <see cref="TaskCanceledException"/> raised although the caller's token was never cancelled.
/// Neither is a <see cref="GitHostingException"/>, so without this they escaped past every
/// <c>catch (GitHostingException)</c> a caller wrote, whenever the machine was offline
/// (ktsu-dev/GitIntegration#155).
/// </para>
/// <para>
/// Cancellation through the caller's own token is not a failure, and passes through unchanged as
/// <see cref="OperationCanceledException"/>.
/// </para>
/// </remarks>
internal static class HostingTransport
{
	/// <summary>
	/// Sends <paramref name="request"/>, reporting a transport failure as a
	/// <see cref="GitHostingRequestException"/>.
	/// </summary>
	/// <param name="client">The client to send through.</param>
	/// <param name="request">The request to send.</param>
	/// <param name="host">The host's name, for the message, such as "GitHub".</param>
	/// <param name="cancellationToken">The caller's token.</param>
	/// <returns>The response, whatever its status.</returns>
	/// <exception cref="GitHostingRequestException">The host could not be reached, or did not answer in time.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
	internal static async Task<HttpResponseMessage> SendAsync(
		HttpClient client, HttpRequestMessage request, string host, CancellationToken cancellationToken)
	{
		try
		{
			return await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
		{
			throw Unreachable(host, exception);
		}
	}

	/// <summary>
	/// Reports whether <paramref name="exception"/> says the request never got an answer, rather than
	/// that the caller cancelled it.
	/// </summary>
	/// <param name="exception">The exception the transport raised.</param>
	/// <param name="cancellationToken">The caller's token.</param>
	/// <returns>
	/// <see langword="true"/> for an <see cref="HttpRequestException"/>, or for an
	/// <see cref="OperationCanceledException"/> raised while the caller's token was not cancelled;
	/// otherwise, <see langword="false"/>.
	/// </returns>
	internal static bool IsTransportFailure(Exception exception, CancellationToken cancellationToken) =>
		exception is HttpRequestException
		|| (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);

	/// <summary>
	/// Creates the <see cref="GitHostingRequestException"/> reporting a transport failure.
	/// </summary>
	/// <param name="host">The host's name, for the message, such as "GitHub".</param>
	/// <param name="exception">The transport failure, kept as the inner exception.</param>
	/// <returns>The exception to throw.</returns>
	internal static GitHostingRequestException Unreachable(string host, Exception exception) =>
		exception is OperationCanceledException
			? new($"{host} did not answer in time.", exception)
			: new($"{host} could not be reached: {exception.Message}", exception);
}
