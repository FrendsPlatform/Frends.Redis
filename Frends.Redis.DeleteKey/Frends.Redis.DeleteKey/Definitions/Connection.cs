namespace Frends.Redis.DeleteKey.Definitions;

using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

/// <summary>
/// Connection info
/// </summary>
public class Connection
{
    /// <summary>
    /// Method to use to connect to Redis
    /// </summary>
    /// <example>ConnectionMethod.SimpleConnectionString</example>
    [DefaultValue(ConnectionMethod.SimpleConnectionString)]
    public ConnectionMethod ConnectionMethod { get; set; } = ConnectionMethod.SimpleConnectionString;

    ///
    /// <summary>
    /// Connection string to Redis.
    /// </summary>
    /// <example>127.0.0.1:6379</example>
    [Required]
    [DisplayFormat(DataFormatString = "Text")]
    public string ConnectionString { get; set; }

    /// <summary>
    /// True: Reuse the Redis connection between Task executions. The connection is cached per connection method and
    /// connection string, and it is closed after one hour without use.
    /// False: A new connection is opened and closed on every execution.
    /// </summary>
    /// <example>false</example>
    [DefaultValue(false)]
    public bool CacheConnection { get; set; }
}
