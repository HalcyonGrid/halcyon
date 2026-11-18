using Halcyon.GridInit;

namespace Halcyon.GridInit.Tests
{
    /// <summary>Test helpers: a set of answers that is good, and variations on it.</summary>
    internal static class Answers
    {
        public static AnswerSet Good(params (string Name, string Value)[] changes)
        {
            AnswerSet set = AnswerSet.WithDefaults();
            set.Set("whip-host", "whip.example.org");
            set.Set("admin-name", "Grid Owner");
            foreach ((string name, string value) in changes)
            {
                if (value == null)
                    set.Remove(name);
                else
                    set.Set(name, value);
            }
            return set;
        }

        public static SecretInputs GoodSecrets() => new SecretInputs { WhipPassword = "whip-password-1", DatabaseAdminPassword = "root-password", AdminPassword = "an-admin-password" };

        public static GridAnswers Make(params (string Name, string Value)[] changes) => GridAnswers.From(Good(changes), GoodSecrets());

        /// <summary>The good answers without one option (to see the problem a missing answer gives).</summary>
        public static AnswerSet Without(string option)
        {
            AnswerSet set = AnswerSet.WithDefaults();
            if (option != "whip-host")
                set.Set("whip-host", "whip.example.org");
            if (option != "admin-name")
                set.Set("admin-name", "Grid Owner");
            return set;
        }
    }
}
