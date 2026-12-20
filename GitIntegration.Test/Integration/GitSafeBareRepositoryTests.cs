// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Runs against a bare repository on a host that sets <c>safe.bareRepository=explicit</c>, where git
/// refuses to discover a bare repository through <c>-C</c>. The repository exists, so the library
/// must report git's refusal rather than answer that nothing is there (ktsu-dev/GitIntegration#323).
/// </summary>
/// <remarks>
/// The setting is applied through <c>GIT_CONFIG_COUNT</c>, which git treats as protected config as
/// this setting requires. The variables are set on this test process, which every other test
/// shares, so the class must not run alongside them.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
[DoNotParallelize]
public class GitSafeBareRepositoryTests
{
	private static EnvironmentScope ExplicitBareRepositories() => new(new Dictionary<string, string>
	{
		["GIT_CONFIG_COUNT"] = "1",
		["GIT_CONFIG_KEY_0"] = "safe.bareRepository",
		["GIT_CONFIG_VALUE_0"] = "explicit",
	});

	[TestMethod]
	public async Task IsClonedReportsTheRefusalRatherThanFalseAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitInitResult init = await IntegrationGitFixture.CreateClient().Init(temporary.Root).Bare()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		using (ExplicitBareRepositories())
		{
			GitCommandException exception = await Assert.ThrowsExactlyAsync<GitCommandException>(
				async () => await init.Repository.IsClonedAsync(cancellationToken).ConfigureAwait(false))
				.ConfigureAwait(false);

			StringAssert.Contains(exception.Message, "safe.bareRepository");
		}
	}

	[TestMethod]
	public async Task OpenAndDiscoverReportTheRefusalRatherThanNoRepositoryAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitClient client = IntegrationGitFixture.CreateClient();
		_ = await client.Init(temporary.Root).Bare().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		using (ExplicitBareRepositories())
		{
			GitCommandException opened = await Assert.ThrowsExactlyAsync<GitCommandException>(
				async () => await client.OpenAsync(temporary.Root, cancellationToken).ConfigureAwait(false))
				.ConfigureAwait(false);
			StringAssert.Contains(opened.Message, "safe.bareRepository");

			GitCommandException discovered = await Assert.ThrowsExactlyAsync<GitCommandException>(
				async () => await client.DiscoverAsync(temporary.Root, cancellationToken).ConfigureAwait(false))
				.ConfigureAwait(false);
			StringAssert.Contains(discovered.Message, "safe.bareRepository");
		}
	}

	[TestMethod]
	public async Task ReinitializingABareRepositoryReportsTheRefusalRatherThanANewRepositoryAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitClient client = IntegrationGitFixture.CreateClient();
		_ = await client.Init(temporary.Root).Bare().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		using (ExplicitBareRepositories())
		{
			GitCommandException exception = await Assert.ThrowsExactlyAsync<GitCommandException>(
				async () => await client.Init(temporary.Root).Bare().ExecuteAsync(cancellationToken).ConfigureAwait(false))
				.ConfigureAwait(false);

			StringAssert.Contains(exception.Message, "safe.bareRepository");
		}
	}

	public TestContext TestContext { get; set; } = null!;
}
