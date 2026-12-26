// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Strings;

/// <summary>
/// Checks that a request which never got an answer surfaces as <see cref="GitHostingRequestException"/>
/// from every hosting call, and that the caller's own cancellation still surfaces as
/// <see cref="OperationCanceledException"/> (ktsu-dev/GitIntegration#155).
/// </summary>
[TestClass]
public sealed class HostingTransportFailureTests
{
	public TestContext TestContext { get; set; } = null!;

	/// <summary>A transport whose every request fails before any response arrives.</summary>
	private sealed class ThrowingHandler(Func<Exception> failure) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			Task.FromException<HttpResponseMessage>(failure());
	}

	/// <summary>A transport that answers only once the request is cancelled.</summary>
	private sealed class HangingHandler : HttpMessageHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
			throw new InvalidOperationException("Unreachable: the delay only ends by cancellation.");
		}
	}

	public enum HostingCall
	{
		DeviceFlowRequestDeviceCode,
		DeviceFlowWaitForToken,
		GitHubGetRepositories,
		GitHubGetPullRequests,
		GitHubCreatePullRequest,
		AzureDevOpsGetRepositories,
		AzureDevOpsGetPullRequests,
		AzureDevOpsCreatePullRequest,
	}

	private static readonly GitHubDeviceCode DeviceCode = new()
	{
		UserCode = "WXYZ-1234",
		VerificationUri = new Uri("https://github.com/login/device"),
		DeviceCode = "dev-abc",
		ExpiresIn = TimeSpan.FromMinutes(15),
		Interval = TimeSpan.FromSeconds(5),
	};

	private static Task InvokeAsync(HostingCall call, HttpMessageHandler handler, CancellationToken cancellationToken)
	{
		GitRepositoryName repository = "example-repo".As<GitRepositoryName>();
		GitProviderOwner owner = "contoso".As<GitProviderOwner>();
		GitHubDeviceFlow flow = new("Iv1.0123456789abcdef".As<GitHubOAuthClientId>(), ["repo"]) { Handler = handler };
		GitHubProvider gitHub = new() { Owner = owner, Handler = handler };
		AzureDevOpsProvider azure = new()
		{
			Owner = owner,
			Project = "ExampleProject".As<AzureDevOpsProjectName>(),
			Handler = handler,
		};

		return call switch
		{
			HostingCall.DeviceFlowRequestDeviceCode => flow.RequestDeviceCodeAsync(cancellationToken),
			HostingCall.DeviceFlowWaitForToken => flow.WaitForTokenAsync(DeviceCode, cancellationToken),
			HostingCall.GitHubGetRepositories => gitHub.GetRepositoriesAsync(cancellationToken),
			HostingCall.GitHubGetPullRequests => gitHub.GetPullRequestsAsync(repository, cancellationToken),
			HostingCall.GitHubCreatePullRequest => CreatePullRequestAsync(gitHub, repository, cancellationToken),
			HostingCall.AzureDevOpsGetRepositories => azure.GetRepositoriesAsync(cancellationToken),
			HostingCall.AzureDevOpsGetPullRequests => azure.GetPullRequestsAsync(repository, cancellationToken),
			HostingCall.AzureDevOpsCreatePullRequest => CreatePullRequestAsync(azure, repository, cancellationToken),
			_ => throw new ArgumentOutOfRangeException(nameof(call)),
		};
	}

	private static Task<GitPullRequest> CreatePullRequestAsync(IGitHostingProvider provider, GitRepositoryName repository, CancellationToken cancellationToken) =>
		provider.CreatePullRequest(repository)
			.From("feature".As<GitBranchName>())
			.Into("main".As<GitBranchName>())
			.Titled("A title".As<GitPullRequestTitle>())
			.ExecuteAsync(cancellationToken);

	[TestMethod]
	[DataRow(HostingCall.DeviceFlowRequestDeviceCode)]
	[DataRow(HostingCall.DeviceFlowWaitForToken)]
	[DataRow(HostingCall.GitHubGetRepositories)]
	[DataRow(HostingCall.GitHubGetPullRequests)]
	[DataRow(HostingCall.GitHubCreatePullRequest)]
	[DataRow(HostingCall.AzureDevOpsGetRepositories)]
	[DataRow(HostingCall.AzureDevOpsGetPullRequests)]
	[DataRow(HostingCall.AzureDevOpsCreatePullRequest)]
	public async Task ReportsAnUnreachableHostAsARequestFailureAsync(HostingCall call)
	{
		HttpRequestException transportFailure = new("No such host is known.");
		using ThrowingHandler handler = new(() => transportFailure);

		GitHostingRequestException exception = await Assert.ThrowsExactlyAsync<GitHostingRequestException>(
			() => InvokeAsync(call, handler, TestContext.CancellationTokenSource.Token)).ConfigureAwait(false);

		Assert.AreSame(transportFailure, exception.InnerException, $"{call}: {exception}");
		StringAssert.Contains(exception.Message, "No such host is known.");
	}

	[TestMethod]
	[DataRow(HostingCall.DeviceFlowRequestDeviceCode)]
	[DataRow(HostingCall.DeviceFlowWaitForToken)]
	[DataRow(HostingCall.GitHubGetRepositories)]
	[DataRow(HostingCall.GitHubGetPullRequests)]
	[DataRow(HostingCall.GitHubCreatePullRequest)]
	[DataRow(HostingCall.AzureDevOpsGetRepositories)]
	[DataRow(HostingCall.AzureDevOpsGetPullRequests)]
	[DataRow(HostingCall.AzureDevOpsCreatePullRequest)]
	public async Task ReportsATimeoutTheCallerDidNotAskForAsARequestFailureAsync(HostingCall call)
	{
		// HttpClient.Timeout surfaces as a TaskCanceledException while the caller's token is untouched.
		TaskCanceledException timeout = new("The request was canceled due to the configured HttpClient.Timeout.");
		using ThrowingHandler handler = new(() => timeout);

		GitHostingRequestException exception = await Assert.ThrowsExactlyAsync<GitHostingRequestException>(
			() => InvokeAsync(call, handler, TestContext.CancellationTokenSource.Token)).ConfigureAwait(false);

		Assert.AreSame(timeout, exception.InnerException, $"{call}: {exception}");
	}

	[TestMethod]
	[DataRow(HostingCall.DeviceFlowRequestDeviceCode)]
	[DataRow(HostingCall.DeviceFlowWaitForToken)]
	[DataRow(HostingCall.GitHubGetRepositories)]
	[DataRow(HostingCall.GitHubGetPullRequests)]
	[DataRow(HostingCall.GitHubCreatePullRequest)]
	[DataRow(HostingCall.AzureDevOpsGetRepositories)]
	[DataRow(HostingCall.AzureDevOpsGetPullRequests)]
	[DataRow(HostingCall.AzureDevOpsCreatePullRequest)]
	public async Task LetsTheCallersOwnCancellationThroughAsync(HostingCall call)
	{
		// Octokit's methods take no token, so the GitHub rows prove the provider links the caller's
		// token into each request itself (ktsu-dev/GitIntegration#232).
		using HangingHandler handler = new();
		using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(
			TestContext.CancellationTokenSource.Token);
		cancellation.CancelAfter(TimeSpan.FromMilliseconds(50));

		OperationCanceledException exception = await Assert.ThrowsAsync<OperationCanceledException>(
			() => InvokeAsync(call, handler, cancellation.Token)).ConfigureAwait(false);

		Assert.AreEqual(cancellation.Token, exception.CancellationToken, $"{call}: {exception}");
	}
}
