using System;
using MySqlConnector;

namespace Halcyon.Database
{
    /// <summary>Creates a Halcyon database on a MySQL server from the embedded schema dumps.</summary>
    public static class SchemaInstaller
    {
        /// <summary>
        /// Opens a connection to the server (no database selected yet) as the given account.
        /// </summary>
        public static MySqlConnection Connect(string host, int? port, string user, string password, string sslMode = null)
        {
            MySqlConnectionStringBuilder builder = new MySqlConnectionStringBuilder
            {
                Server = host,
                UserID = user,
                Password = password ?? string.Empty,
                Pooling = false,
                // The upgrade scripts look a column up and then run the statement they build (SET @x := ...; PREPARE).
                AllowUserVariables = true,
            };
            if (port.HasValue)
                builder.Port = (uint)port.Value;
            if (sslMode != null)
                builder.SslMode = Enum.Parse<MySqlSslMode>(sslMode);

            MySqlConnection connection = new MySqlConnection(builder.ConnectionString);
            try
            {
                connection.Open();

                // The dumps predate MySQL's strict modes (zero dates, columns without defaults), and MySQL 8.4
                // refuses to load them under its default sql_mode. Clear it for this session only; the server's
                // setting, and what the simulator's own sessions use, are not touched.
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SET SESSION sql_mode = ''";
                    command.ExecuteNonQuery();
                }
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Creates the schema (the database) if it is missing, as utf8mb4 with the collation Halcyon's resident text uses, written out:
        /// a table another tool creates there later without a character set then gets a safe default (MySQL 8's own is utf8mb4_0900_ai_ci,
        /// and a join between two collations of one character set is error 1267; an older server's is latin1). An existing database's
        /// default is not changed, and the dumps name the character set of every table.
        /// </summary>
        public static void CreateSchema(MySqlConnection connection, string schema)
        {
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText = "CREATE DATABASE IF NOT EXISTS " + Quote(schema) + " CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci";
                command.ExecuteNonQuery();
            }
        }

        /// <summary>How many tables the schema holds already.</summary>
        public static long CountTables(MySqlConnection connection, string schema)
        {
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = @schema";
                command.Parameters.AddWithValue("@schema", schema);
                return Convert.ToInt64(command.ExecuteScalar());
            }
        }

        /// <summary>
        /// Runs a schema dump in the given database. The dumps drop some tables before creating them, so
        /// this destroys what is already there: callers that mean to protect data check <see cref="CountTables"/> first.
        /// </summary>
        public static void Load(MySqlConnection connection, string schema, SchemaKind kind)
        {
            connection.ChangeDatabase(schema);

            foreach (string statement in SqlScript.Split(Schemas.Read(kind)))
            {
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = statement;
                    try
                    {
                        command.ExecuteNonQuery();
                    }
                    catch (MySqlException e)
                    {
                        string shown = statement.Length > 400 ? statement.Substring(0, 400) + "..." : statement;
                        throw new InvalidOperationException(
                            string.Format("Error {0}\nWhile executing query:\n{1}", e.Message, shown), e);
                    }
                }
            }
        }

        /// <summary>The name quoted for use as an identifier in a statement.</summary>
        public static string Quote(string identifier)
        {
            return "`" + identifier.Replace("`", "``") + "`";
        }
    }
}
