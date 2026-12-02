using NUnit.Framework;

// The wire tool reads HALCYON_WIRE_VIEWER and HALCYON_SL_CHECKS from the environment, and a person who runs the real
// checks keeps them set in their shell. The tests describe what the tool does when they are NOT set (a usage error
// for "no viewer named"), so they start from an environment without them and put it back afterwards.
[SetUpFixture]
public class HermeticEnvironment
{
    private static readonly string[] s_variables = { "HALCYON_WIRE_VIEWER", "HALCYON_SL_CHECKS" };
    private readonly System.Collections.Generic.Dictionary<string, string> m_saved = new System.Collections.Generic.Dictionary<string, string>();

    [OneTimeSetUp]
    public void ClearTheToolsVariables()
    {
        foreach (string name in s_variables)
        {
            m_saved[name] = System.Environment.GetEnvironmentVariable(name);
            System.Environment.SetEnvironmentVariable(name, null);
        }
    }

    [OneTimeTearDown]
    public void PutThemBack()
    {
        foreach (var pair in m_saved)
            System.Environment.SetEnvironmentVariable(pair.Key, pair.Value);
    }
}
