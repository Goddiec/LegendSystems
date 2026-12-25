using System.Data;
using System.Reflection;
using MySqlConnector;

namespace LegendSystems.API.Data
{
    public sealed class CashbookDbContext
    {
        public CashbookDatabase Database { get; }
        public CashbookDbContext(MySqlConnection connection) => Database = new CashbookDatabase(connection);
    }

    public sealed class CashbookDatabase
    {
        private readonly MySqlConnection _connection;
        private MySqlTransaction? _transaction;
        internal CashbookDatabase(MySqlConnection connection) => _connection = connection;

        public async Task<CashbookDbTransaction> BeginTransactionAsync()
        {
            _transaction = await _connection.BeginTransactionAsync();
            return new CashbookDbTransaction(_transaction);
        }

        public CashbookSqlQuery<T> SqlQueryRaw<T>(string sql, params object[] parameters) where T : new()
            => new(_connection, sql, parameters, _transaction);

        public async Task<int> ExecuteSqlRawAsync(string sql, params object[] parameters)
        {
            await using var command = new MySqlCommand(sql, _connection, _transaction);
            AddParameters(command, parameters);
            return await command.ExecuteNonQueryAsync();
        }

        internal static void AddParameters(MySqlCommand command, object[] parameters)
        {
            foreach (var item in parameters ?? Array.Empty<object>())
            {
                if (item is MySqlParameter parameter)
                    command.Parameters.Add(new MySqlParameter(parameter.ParameterName, parameter.Value) { MySqlDbType = parameter.MySqlDbType });
                else
                    throw new InvalidOperationException("Unsupported SQL parameter type: " + item?.GetType().FullName);
            }
        }
    }

    public sealed class CashbookDbTransaction : IAsyncDisposable
    {
        private readonly MySqlTransaction _transaction;
        internal CashbookDbTransaction(MySqlTransaction transaction) => _transaction = transaction;
        public Task CommitAsync() => _transaction.CommitAsync();
        public Task RollbackAsync() => _transaction.RollbackAsync();
        public ValueTask DisposeAsync() => _transaction.DisposeAsync();
    }

    public sealed class CashbookSqlQuery<T> where T : new()
    {
        private readonly MySqlConnection _connection;
        private readonly string _sql;
        private readonly object[] _parameters;
        private readonly MySqlTransaction? _transaction;
        internal CashbookSqlQuery(MySqlConnection connection, string sql, object[] parameters, MySqlTransaction? transaction)
        { _connection = connection; _sql = sql; _parameters = parameters ?? Array.Empty<object>(); _transaction = transaction; }

        public async Task<List<T>> ToListAsync()
        {
            var list = new List<T>();
            await using var command = new MySqlCommand(_sql, _connection, _transaction);
            CashbookDatabase.AddParameters(command, _parameters);
            await using var reader = await command.ExecuteReaderAsync();
            var properties = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite).ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            while (await reader.ReadAsync())
            {
                var item = new T();
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    if (!properties.TryGetValue(reader.GetName(i), out var property) || reader.IsDBNull(i)) continue;
                    var target = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                    try
                    {
                        object value = target == typeof(DateTime) ? Convert.ToDateTime(reader.GetValue(i)) :
                            target.IsEnum ? Enum.ToObject(target, reader.GetValue(i)) :
                            Convert.ChangeType(reader.GetValue(i), target, System.Globalization.CultureInfo.InvariantCulture);
                        property.SetValue(item, value);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException($"Cannot map database column '{reader.GetName(i)}' to {typeof(T).Name}.{property.Name}.", ex);
                    }
                }
                list.Add(item);
            }
            return list;
        }

        public async Task<T> SingleAsync()
        {
            var rows = await ToListAsync();
            if (rows.Count != 1) throw new InvalidOperationException($"Expected exactly one {typeof(T).Name} row, received {rows.Count}.");
            return rows[0];
        }
    }
}
