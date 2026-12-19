// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Collections.Generic;

/// <summary>Sets environment variables on this process and restores their previous values on dispose.</summary>
internal sealed class EnvironmentScope : IDisposable
{
	private readonly Dictionary<string, string?> _previous = new(StringComparer.Ordinal);

	public EnvironmentScope(Dictionary<string, string> values)
	{
		foreach ((string name, string value) in values)
		{
			_previous[name] = Environment.GetEnvironmentVariable(name);
			Environment.SetEnvironmentVariable(name, value);
		}
	}

	public void Dispose()
	{
		foreach ((string name, string? value) in _previous)
		{
			Environment.SetEnvironmentVariable(name, value);
		}
	}
}
