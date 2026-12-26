using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>
/// Builds the demo database: a small store with categories, products, customers, orders and order items (about 2,500
/// rows), two views and a few indexes, from a fixed seed so every run (and every screenshot) sees the same data.
/// Plays the role of cellar's demo Postgres seed (<c>docker/demo-postgres</c>), in SQLite.
/// </summary>
public static class DemoDatabase
{
    /// <summary>Bumped when the generated schema or data changes, so an old file is rebuilt.</summary>
    public const int Version = 2;

    public const int CustomerCount = 240;
    public const int OrderCount = 600;

    /// <summary>The app's data folder: <c>&lt;LocalApplicationData&gt;/gpui-samples/DatabaseExplorer</c>, else under the temp folder.</summary>
    public static string AppFolder
    {
        get
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
            if (string.IsNullOrEmpty(root))
            {
                root = System.IO.Path.GetTempPath();
            }
            return System.IO.Path.Combine(root, "gpui-samples", "DatabaseExplorer");
        }
    }

    /// <summary>Where the demo lives: in <see cref="AppFolder"/>.</summary>
    public static string DefaultPath => System.IO.Path.Combine(AppFolder, "store-demo.sqlite");

    /// <summary>Creates the demo at <paramref name="path"/> unless an up-to-date one is already there; returns the path.</summary>
    public static string EnsureCreated(string path)
    {
        if (File.Exists(path) && ReadVersion(path) == Version)
        {
            return path;
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        string building = path + ".building";
        File.Delete(building);
        Create(building);
        File.Move(building, path, overwrite: true);
        return path;
    }

    private static int ReadVersion(string path)
    {
        try
        {
            using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version";
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        catch (SqliteException)
        {
            return -1;
        }
    }

    private static readonly string[] s_firstNames =
    [
        "Olivia", "Liam", "Emma", "Noah", "Ava", "Elijah", "Sophia", "Lucas", "Mia", "Mateo", "Amelia", "Levi", "Harper",
        "Ezra", "Evelyn", "Kai", "Luna", "Aria", "Hiro", "Chloe", "Ines", "Rafael", "Zoe", "Omar", "Leila", "Jonas",
        "Freya", "Malik", "Priya", "Tomás", "Yuki", "Nora", "Anton", "Sana", "Felix", "Ingrid",
    ];

    private static readonly string[] s_lastNames =
    [
        "Smith", "Garcia", "Chen", "Müller", "Rossi", "Kowalski", "Nguyen", "Okafor", "Silva", "Johansson", "Tanaka",
        "Dubois", "Novak", "Patel", "Haddad", "O'Brien", "Kim", "Fischer", "Moreau", "Costa", "Larsen", "Ivanova",
        "Herrera", "Bauer", "Sato", "Andersen",
    ];

    private static readonly (string City, string Country)[] s_cities =
    [
        ("Lisbon", "Portugal"), ("Berlin", "Germany"), ("Munich", "Germany"), ("Paris", "France"), ("Lyon", "France"),
        ("Madrid", "Spain"), ("Milan", "Italy"), ("Amsterdam", "Netherlands"), ("Stockholm", "Sweden"), ("Oslo", "Norway"),
        ("Copenhagen", "Denmark"), ("Warsaw", "Poland"), ("Vienna", "Austria"), ("Zurich", "Switzerland"), ("Dublin", "Ireland"),
        ("London", "United Kingdom"), ("Toronto", "Canada"), ("Austin", "United States"), ("Seattle", "United States"),
        ("Tokyo", "Japan"), ("Seoul", "South Korea"), ("São Paulo", "Brazil"), ("Melbourne", "Australia"),
    ];

    private static readonly (string Category, string[] Products, double MinPrice, double MaxPrice)[] s_catalog =
    [
        ("Coffee", ["Ethiopia Yirgacheffe", "Colombia Huila", "Kenya AA", "Guatemala Antigua", "House Espresso Blend", "Decaf Swiss Water", "Brazil Cerrado", "Sumatra Mandheling"], 11, 24),
        ("Tea", ["Sencha", "Assam Breakfast", "Darjeeling First Flush", "Jasmine Pearls", "Rooibos Vanilla", "Earl Grey"], 7, 19),
        ("Brewing", ["Pour-over Dripper", "Glass Carafe 600 ml", "Paper Filters (100)", "Gooseneck Kettle", "French Press 1 L", "AeroPress", "Cold Brew Jar"], 6, 89),
        ("Grinders", ["Hand Grinder", "Burr Grinder Pro", "Travel Grinder"], 39, 249),
        ("Machines", ["Espresso Machine One", "Moka Pot 6 cup", "Milk Frother"], 29, 699),
        ("Cups & Mugs", ["Ceramic Mug", "Double-wall Glass", "Travel Tumbler", "Espresso Cups (2)", "Latte Bowl"], 9, 32),
        ("Accessories", ["Digital Scale", "Tamper 58 mm", "Knock Box", "Cleaning Tablets", "Barista Towel", "Storage Canister"], 5, 59),
        ("Gifts", ["Tasting Set", "Gift Card", "Subscription Box (3 mo)"], 25, 120),
    ];

    private static readonly string[] s_statuses = ["delivered", "delivered", "delivered", "delivered", "shipped", "shipped", "processing", "pending", "cancelled", "refunded"];

    /// <summary>Writes the demo schema and data into a new database at <paramref name="path"/>.</summary>
    public static void Create(string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        connection.Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        Exec(connection, """
            CREATE TABLE categories (
              id INTEGER PRIMARY KEY,
              name TEXT NOT NULL UNIQUE,
              description TEXT
            );
            CREATE TABLE products (
              id INTEGER PRIMARY KEY,
              sku TEXT NOT NULL UNIQUE,
              name TEXT NOT NULL,
              category_id INTEGER NOT NULL REFERENCES categories(id),
              price REAL NOT NULL,
              stock INTEGER NOT NULL DEFAULT 0,
              discontinued BOOLEAN NOT NULL DEFAULT 0,
              created_at DATETIME NOT NULL
            );
            CREATE TABLE customers (
              id INTEGER PRIMARY KEY,
              first_name TEXT NOT NULL,
              last_name TEXT NOT NULL,
              email TEXT NOT NULL,
              phone TEXT,
              city TEXT NOT NULL,
              country TEXT NOT NULL,
              signed_up DATE NOT NULL,
              loyalty_points INTEGER
            );
            CREATE TABLE orders (
              id INTEGER PRIMARY KEY,
              customer_id INTEGER NOT NULL REFERENCES customers(id),
              ordered_at DATETIME NOT NULL,
              status TEXT NOT NULL,
              shipped_at DATETIME,
              total REAL NOT NULL DEFAULT 0,
              note TEXT
            );
            CREATE TABLE order_items (
              order_id INTEGER NOT NULL REFERENCES orders(id),
              line INTEGER NOT NULL,
              product_id INTEGER NOT NULL REFERENCES products(id),
              quantity INTEGER NOT NULL,
              unit_price REAL NOT NULL,
              PRIMARY KEY (order_id, line)
            );
            CREATE UNIQUE INDEX idx_customers_email ON customers(email);
            CREATE INDEX idx_orders_customer ON orders(customer_id, ordered_at);
            CREATE INDEX idx_orders_status ON orders(status);
            CREATE INDEX idx_order_items_product ON order_items(product_id);
            CREATE INDEX idx_products_category ON products(category_id);
            """, transaction);

        var random = new Random(20240611);
        var epoch = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        using (SqliteCommand insert = Prepare(connection, transaction, "INSERT INTO categories (id, name, description) VALUES ($1, $2, $3)", 3))
        {
            for (int i = 0; i < s_catalog.Length; i++)
            {
                Run(insert, i + 1, s_catalog[i].Category, i % 3 == 2 ? null : $"{s_catalog[i].Category} for home and café brewing");
            }
        }

        List<double> prices = [0];
        using (SqliteCommand insert = Prepare(connection, transaction, "INSERT INTO products (id, sku, name, category_id, price, stock, discontinued, created_at) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)", 8))
        {
            int id = 1;
            for (int c = 0; c < s_catalog.Length; c++)
            {
                (string category, string[] products, double min, double max) = s_catalog[c];
                foreach (string product in products)
                {
                    double price = Math.Round(min + (random.NextDouble() * (max - min)), 0) - 0.01;
                    prices.Add(price);
                    string sku = $"{category[..2].ToUpperInvariant()}-{id:D4}";
                    Run(insert, id, sku, product, c + 1, price, random.Next(0, 180), random.Next(12) == 0 ? 1 : 0,
                        Timestamp(epoch.AddDays(-random.Next(60, 700)).AddMinutes(random.Next(0, 1440))));
                    id++;
                }
            }
        }
        int productCount = prices.Count - 1;

        using (SqliteCommand insert = Prepare(connection, transaction, "INSERT INTO customers (id, first_name, last_name, email, phone, city, country, signed_up, loyalty_points) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9)", 9))
        {
            for (int id = 1; id <= CustomerCount; id++)
            {
                string first = s_firstNames[random.Next(s_firstNames.Length)], last = s_lastNames[random.Next(s_lastNames.Length)];
                (string city, string country) = s_cities[random.Next(s_cities.Length)];
                string email = $"{Ascii(first)}.{Ascii(last)}{id}@example.com".ToLowerInvariant();
                string? phone = random.Next(4) == 0 ? null : $"+{random.Next(1, 99)} {random.Next(100, 999)} {random.Next(100, 999)} {random.Next(1000, 9999)}";
                object? points = random.Next(5) == 0 ? null : random.Next(0, 4000);
                Run(insert, id, first, last, email, phone, city, country, epoch.AddDays(-random.Next(0, 900)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), points);
            }
        }

        using SqliteCommand insertOrder = Prepare(connection, transaction, "INSERT INTO orders (id, customer_id, ordered_at, status, shipped_at, total, note) VALUES ($1, $2, $3, $4, $5, $6, $7)", 7);
        using SqliteCommand insertItem = Prepare(connection, transaction, "INSERT INTO order_items (order_id, line, product_id, quantity, unit_price) VALUES ($1, $2, $3, $4, $5)", 5);
        string[] notes = ["Gift wrap, please", "Leave at the door", "Call before delivery", "Second floor, ring twice"];
        Span<(int Product, int Quantity)> itemBuffer = stackalloc (int, int)[4];
        for (int id = 1; id <= OrderCount; id++)
        {
            DateTime ordered = epoch.AddMinutes(random.Next(0, 700 * 1440)).AddDays(-200);
            string status = s_statuses[random.Next(s_statuses.Length)];
            string? shipped = status is "shipped" or "delivered" or "refunded" ? Timestamp(ordered.AddHours(random.Next(12, 96))) : null;
            int lines = 1 + random.Next(4);
            Span<(int Product, int Quantity)> items = itemBuffer[..lines];
            double total = 0;
            for (int line = 0; line < lines; line++)
            {
                int product = 1 + random.Next(productCount);
                int quantity = random.Next(6) == 0 ? random.Next(2, 6) : 1;
                items[line] = (product, quantity);
                total += quantity * prices[product];
            }
            Run(insertOrder, id, 1 + (int)(Math.Pow(random.NextDouble(), 1.6) * CustomerCount), Timestamp(ordered), status, shipped, Math.Round(total, 2),
                random.Next(9) == 0 ? notes[random.Next(notes.Length)] : null);
            for (int line = 0; line < lines; line++)
            {
                Run(insertItem, id, line + 1, items[line].Product, items[line].Quantity, prices[items[line].Product]);
            }
        }

        Exec(connection, """
            CREATE VIEW customer_totals AS
              SELECT c.id, c.first_name || ' ' || c.last_name AS customer, c.country,
                     count(o.id) AS orders, round(sum(o.total), 2) AS revenue, max(o.ordered_at) AS last_order
              FROM customers c LEFT JOIN orders o ON o.customer_id = c.id AND o.status NOT IN ('cancelled', 'refunded')
              GROUP BY c.id;
            CREATE VIEW product_sales AS
              SELECT p.sku, p.name, cat.name AS category, sum(i.quantity) AS units, round(sum(i.quantity * i.unit_price), 2) AS revenue
              FROM order_items i JOIN products p ON p.id = i.product_id JOIN categories cat ON cat.id = p.category_id
              GROUP BY p.id ORDER BY revenue DESC;
            """, transaction);
        Exec(connection, $"PRAGMA user_version = {Version}", transaction);
        transaction.Commit();
    }

    private static string Timestamp(DateTime value) => value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Email-safe spelling of a name (the app runs with invariant globalization, so no Unicode normalization).</summary>
    private static string Ascii(string name) =>
        new([.. name.Select(c => c switch
        {
            'á' or 'à' or 'ã' or 'â' or 'ä' => 'a',
            'é' or 'è' or 'ê' or 'ë' => 'e',
            'í' or 'ì' => 'i',
            'ó' or 'ò' or 'õ' or 'ô' or 'ö' => 'o',
            'ú' or 'ù' or 'ü' => 'u',
            'ç' => 'c',
            'ñ' => 'n',
            char other => other,
        }).Where(char.IsAsciiLetter)]);

    private static void Exec(SqliteConnection connection, string sql, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static SqliteCommand Prepare(SqliteConnection connection, SqliteTransaction transaction, string sql, int parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        for (int i = 1; i <= parameters; i++)
        {
            command.Parameters.Add(new SqliteParameter("$" + i.ToString(CultureInfo.InvariantCulture), null));
        }
        return command;
    }

    private static void Run(SqliteCommand command, params object?[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            command.Parameters[i].Value = values[i] ?? DBNull.Value;
        }
        command.ExecuteNonQuery();
    }
}
