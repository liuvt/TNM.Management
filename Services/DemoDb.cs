using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using TNM.Management.Models;
using TNM.Management.Security;

namespace TNM.Management.Services;

/// <summary>
/// Core database service for Dashboard, IMEI Inventory, Device Subscriptions/Renewals, Finance & Reports.
/// </summary>
public sealed class DemoDb
{
    public long ActorId { get; set; } = 0;
    private readonly string _path;
    private readonly string _contentRoot;

    public DemoDb(IWebHostEnvironment env)
    {
        _contentRoot = env.ContentRootPath;
        var dir = Path.Combine(env.ContentRootPath, "App_Data");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "tnm-local.db");
    }
    private SqliteConnection Open()
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            ForeignKeys = true,
            DefaultTimeout = 8,
            Pooling = true
        }.ToString());
        c.Open(); AuditRuntime.Attach(c, () => ActorId);
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "PRAGMA busy_timeout=8000;";
            cmd.ExecuteNonQuery();
        }
        return c;
    }
    private static SqliteCommand Cmd(SqliteConnection c, SqliteTransaction? tx, string sql,
        params (string name, object? value)[] parameters)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }
    private static long N(SqliteConnection c, SqliteTransaction? tx, string sql,
        params (string, object?)[] args)
    {
        using var cmd = Cmd(c, tx, sql, args);
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0);
    }
    private static string S(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetString(i);
    private static long L(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0 : r.GetInt64(i);
    private static List<T> Query<T>(SqliteConnection c, string sql, Func<SqliteDataReader,T> map,
        params (string, object?)[] args)
    {
        using var cmd = Cmd(c, null, sql, args);
        using var reader = cmd.ExecuteReader();
        var result = new List<T>();
        while (reader.Read()) result.Add(map(reader));
        return result;
    }
    private static List<T> QueryTx<T>(SqliteConnection c, SqliteTransaction tx, string sql, Func<SqliteDataReader,T> map,
        params (string, object?)[] args)
    {
        using var cmd = Cmd(c, tx, sql, args);
        using var reader = cmd.ExecuteReader();
        var result = new List<T>();
        while (reader.Read()) result.Add(map(reader));
        return result;
    }
    private static void Exec(SqliteConnection c, SqliteTransaction? tx, string sql,
        params (string, object?)[] args)
    {
        using var cmd = Cmd(c, tx, sql, args);
        cmd.ExecuteNonQuery();
    }
    private T Tx<T>(Func<SqliteConnection,SqliteTransaction,T> action)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        try
        {
            var result = action(c,tx);
            tx.Commit();
            NotifyNavCountsChanged();
            return result;
        }
        catch { tx.Rollback(); throw; }
    }
    private bool IsMainDeveloper(SqliteConnection c, SqliteTransaction? tx, long actorId = 0)
    {
        var id = actorId > 0 ? actorId : ActorId;
        return id > 0 && N(c, tx, "SELECT COUNT(*) FROM app_users WHERE id=$u AND LOWER(username)='vanlt_it'", ("$u", id)) > 0;
    }
    private void Log(SqliteConnection c, SqliteTransaction tx, string action, string entity,
        long entityId, string message)
    {
        if (IsMainDeveloper(c, tx)) return;
        Exec(c, tx,
            "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,$a,$e,$id,$d)",
            ("$actor",ActorId > 0 ? ActorId : null),("$a",action),("$e",entity),("$id",entityId),("$d",message));
    }

    public void Initialize()
    {
        using var c = Open();
        Exec(c, null, "PRAGMA journal_mode=WAL;");
        Exec(c, null, File.ReadAllText(Path.Combine(_contentRoot, "Data", "schema.sql")));
        Exec(c, null, "DROP TRIGGER IF EXISTS v7_product_sku_immutable;");
        if (N(c, null, "SELECT count(*) FROM app_users") == 0)
        {
            var demo = Environment.GetEnvironmentVariable("TNM_SEED_DEMO") == "1";
            Exec(c, null, File.ReadAllText(Path.Combine(_contentRoot, "Data", demo ? "seed.sql" : "seed_empty.sql")));
        }
        Exec(c, null, "INSERT OR IGNORE INTO warehouse_locations(warehouse_id,code,name) SELECT id,'MAIN','Vị trí chính' FROM warehouses");
        var cgCols = Query(c, "PRAGMA table_info(customer_groups)", r => S(r, 1));
        if (!cgCols.Any(x => string.Equals(x, "parent_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE customer_groups ADD COLUMN parent_id INTEGER REFERENCES customer_groups(id)");

        var custCols = Query(c, "PRAGMA table_info(customers)", r => S(r, 1));
        if (!custCols.Any(x => string.Equals(x, "representative_name", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE customers ADD COLUMN representative_name TEXT NOT NULL DEFAULT ''");
        if (!custCols.Any(x => string.Equals(x, "seller_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE customers ADD COLUMN seller_id INTEGER REFERENCES v7_sellers(id)");
        if (!custCols.Any(x => string.Equals(x, "sub_group_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE customers ADD COLUMN sub_group_id INTEGER REFERENCES customer_groups(id)");

        var actSchemaCols = Query(c, "PRAGMA table_info(activations)", r => S(r, 1));
        if (!actSchemaCols.Any(x => string.Equals(x, "notes", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN notes TEXT NOT NULL DEFAULT ''");

        var suCols = Query(c, "PRAGMA table_info(stock_units)", r => S(r, 1));
        if (!suCols.Any(x => string.Equals(x, "notes", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE stock_units ADD COLUMN notes TEXT NOT NULL DEFAULT ''");
        if (!suCols.Any(x => string.Equals(x, "consigned_order_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE stock_units ADD COLUMN consigned_order_id INTEGER REFERENCES v7_orders(id)");
        if (!suCols.Any(x => string.Equals(x, "consigned_holder_type", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE stock_units ADD COLUMN consigned_holder_type TEXT NOT NULL DEFAULT ''");
        if (!suCols.Any(x => string.Equals(x, "consigned_supplier_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE stock_units ADD COLUMN consigned_supplier_id INTEGER REFERENCES suppliers(id)");
        if (!suCols.Any(x => string.Equals(x, "consigned_holder_name", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE stock_units ADD COLUMN consigned_holder_name TEXT NOT NULL DEFAULT ''");

        var ordSchemaCols = Query(c, "PRAGMA table_info(v7_orders)", r => S(r, 1));
        if (ordSchemaCols.Count > 0)
        {
            if (!ordSchemaCols.Any(x => string.Equals(x, "consignment_holder_type", StringComparison.OrdinalIgnoreCase)))
                Exec(c, null, "ALTER TABLE v7_orders ADD COLUMN consignment_holder_type TEXT NOT NULL DEFAULT ''");
            if (!ordSchemaCols.Any(x => string.Equals(x, "consignment_supplier_id", StringComparison.OrdinalIgnoreCase)))
                Exec(c, null, "ALTER TABLE v7_orders ADD COLUMN consignment_supplier_id INTEGER REFERENCES suppliers(id)");
            if (!ordSchemaCols.Any(x => string.Equals(x, "parent_consignment_order_id", StringComparison.OrdinalIgnoreCase)))
                Exec(c, null, "ALTER TABLE v7_orders ADD COLUMN parent_consignment_order_id INTEGER REFERENCES v7_orders(id)");
        }

        var ordLineSchemaCols = Query(c, "PRAGMA table_info(v7_order_lines)", r => S(r, 1));
        if (ordLineSchemaCols.Count > 0)
        {
            if (!ordLineSchemaCols.Any(x => string.Equals(x, "consignment_line_status", StringComparison.OrdinalIgnoreCase)))
                Exec(c, null, "ALTER TABLE v7_order_lines ADD COLUMN consignment_line_status TEXT NOT NULL DEFAULT ''");
            if (!ordLineSchemaCols.Any(x => string.Equals(x, "consumed_by_order_id", StringComparison.OrdinalIgnoreCase)))
                Exec(c, null, "ALTER TABLE v7_order_lines ADD COLUMN consumed_by_order_id INTEGER REFERENCES v7_orders(id)");
            if (!ordLineSchemaCols.Any(x => string.Equals(x, "returned_at", StringComparison.OrdinalIgnoreCase)))
                Exec(c, null, "ALTER TABLE v7_order_lines ADD COLUMN returned_at TEXT NOT NULL DEFAULT ''");
            if (!ordLineSchemaCols.Any(x => string.Equals(x, "returned_warehouse_id", StringComparison.OrdinalIgnoreCase)))
                Exec(c, null, "ALTER TABLE v7_order_lines ADD COLUMN returned_warehouse_id INTEGER REFERENCES warehouses(id)");
        }

        var renCols = Query(c, "PRAGMA table_info(renewals)", r => S(r, 1));
        if (!renCols.Any(x => string.Equals(x, "v7_order_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE renewals ADD COLUMN v7_order_id INTEGER REFERENCES v7_orders(id)");
        if (!renCols.Any(x => string.Equals(x, "customer_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE renewals ADD COLUMN customer_id INTEGER REFERENCES customers(id)");
        if (!renCols.Any(x => string.Equals(x, "seller_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE renewals ADD COLUMN seller_id INTEGER REFERENCES v7_sellers(id)");
        if (!renCols.Any(x => string.Equals(x, "seller_name", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE renewals ADD COLUMN seller_name TEXT NOT NULL DEFAULT ''");
        if (!renCols.Any(x => string.Equals(x, "duration_months", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE renewals ADD COLUMN duration_months INTEGER NOT NULL DEFAULT 12");
        if (!renCols.Any(x => string.Equals(x, "is_locked", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE renewals ADD COLUMN is_locked INTEGER NOT NULL DEFAULT 0");
        if (!renCols.Any(x => string.Equals(x, "locked_at", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE renewals ADD COLUMN locked_at TEXT");
        if (!renCols.Any(x => string.Equals(x, "locked_by", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE renewals ADD COLUMN locked_by INTEGER REFERENCES app_users(id)");

        // Nâng cấp schema Kiểm kê kho chuẩn ERP lớn (idempotent)
        Exec(c, null, @"
            CREATE TABLE IF NOT EXISTS stock_count_settings(
              id INTEGER PRIMARY KEY CHECK(id = 1),
              is_feature_locked INTEGER NOT NULL DEFAULT 0,
              lock_reason TEXT NOT NULL DEFAULT '',
              locked_by INTEGER REFERENCES app_users(id),
              locked_at TEXT
            );
            INSERT OR IGNORE INTO stock_count_settings(id, is_feature_locked, lock_reason) VALUES(1, 0, '');
            CREATE TABLE IF NOT EXISTS stock_count_imei_lines(
              id INTEGER PRIMARY KEY,
              count_id INTEGER NOT NULL REFERENCES quantity_counts(id) ON DELETE CASCADE,
              product_id INTEGER REFERENCES products(id),
              stock_unit_id INTEGER REFERENCES stock_units(id),
              imei TEXT NOT NULL,
              in_book INTEGER NOT NULL DEFAULT 1,
              is_scanned INTEGER NOT NULL DEFAULT 0,
              match_status TEXT NOT NULL DEFAULT 'MISSING',
              system_status_note TEXT NOT NULL DEFAULT '',
              line_note TEXT NOT NULL DEFAULT '',
              UNIQUE(count_id, imei)
            );");

        var qcCols = Query(c, "PRAGMA table_info(quantity_counts)", r => S(r, 1));
        if (qcCols.Count > 0)
        {
            void AddQcCol(string col, string ddl)
            {
                if (!qcCols.Any(x => string.Equals(x, col, StringComparison.OrdinalIgnoreCase)))
                    Exec(c, null, $"ALTER TABLE quantity_counts ADD COLUMN {col} {ddl}");
            }
            AddQcCol("workflow_stage", "TEXT NOT NULL DEFAULT 'DRAFT'");
            AddQcCol("count_scope", "TEXT NOT NULL DEFAULT 'QUANTITY'");
            AddQcCol("freeze_warehouse", "INTEGER NOT NULL DEFAULT 0");
            AddQcCol("submitted_by", "INTEGER REFERENCES app_users(id)");
            AddQcCol("submitted_at", "TEXT");
            AddQcCol("is_session_locked", "INTEGER NOT NULL DEFAULT 0");
            AddQcCol("session_locked_by", "INTEGER REFERENCES app_users(id)");
            AddQcCol("session_locked_at", "TEXT");
            AddQcCol("reopen_count", "INTEGER NOT NULL DEFAULT 0");
            AddQcCol("reopened_by", "INTEGER REFERENCES app_users(id)");
            AddQcCol("reopened_at", "TEXT");
            AddQcCol("reopen_reason", "TEXT NOT NULL DEFAULT ''");
            AddQcCol("cancel_reason", "TEXT NOT NULL DEFAULT ''");
            AddQcCol("cancelled_by", "INTEGER REFERENCES app_users(id)");
            AddQcCol("cancelled_at", "TEXT");
            Exec(c, null, "UPDATE quantity_counts SET workflow_stage=status WHERE status IN ('APPROVED','CANCELLED') AND COALESCE(workflow_stage,'DRAFT')='DRAFT'");
        }

        var qclCols = Query(c, "PRAGMA table_info(quantity_count_lines)", r => S(r, 1));
        if (qclCols.Count > 0)
        {
            if (!qclCols.Any(x => string.Equals(x, "line_note", StringComparison.OrdinalIgnoreCase)))
                Exec(c, null, "ALTER TABLE quantity_count_lines ADD COLUMN line_note TEXT NOT NULL DEFAULT ''");
            if (!qclCols.Any(x => string.Equals(x, "is_counted", StringComparison.OrdinalIgnoreCase)))
                Exec(c, null, "ALTER TABLE quantity_count_lines ADD COLUMN is_counted INTEGER NOT NULL DEFAULT 1");
        }

        var invCols = Query(c, "PRAGMA table_info(invoices)", r => S(r, 1));
        var invHasDelAt = invCols.Any(x => string.Equals(x, "deleted_at", StringComparison.OrdinalIgnoreCase));
        var invDelFilter = invHasDelAt ? "AND i.deleted_at IS NULL" : "";
        Exec(c, null, $@"
            UPDATE renewals
            SET customer_id = COALESCE(
                (SELECT i.customer_id FROM invoices i WHERE i.renewal_id = renewals.id AND i.customer_id IS NOT NULL AND i.status <> 'VOID' {invDelFilter} ORDER BY i.id DESC LIMIT 1),
                (SELECT a.customer_id FROM activations a WHERE a.id = renewals.activation_id)
            )
            WHERE customer_id IS NULL;");
        if (!invCols.Any(x => string.Equals(x, "is_locked", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE invoices ADD COLUMN is_locked INTEGER NOT NULL DEFAULT 0");
        if (!invCols.Any(x => string.Equals(x, "locked_at", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE invoices ADD COLUMN locked_at TEXT");
        if (!invCols.Any(x => string.Equals(x, "locked_by", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE invoices ADD COLUMN locked_by INTEGER REFERENCES app_users(id)");
        if (!invCols.Any(x => string.Equals(x, "offset_vnd", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE invoices ADD COLUMN offset_vnd INTEGER NOT NULL DEFAULT 0");

        Exec(c, null, @"
            CREATE TABLE IF NOT EXISTS expense_categories(
                id INTEGER PRIMARY KEY,
                code TEXT NOT NULL UNIQUE,
                direction TEXT NOT NULL DEFAULT 'OUT',
                name TEXT NOT NULL,
                group_name TEXT NOT NULL DEFAULT 'Chi phí Vận hành & Quản lý',
                target_entity TEXT NOT NULL DEFAULT 'FREE',
                default_note TEXT NOT NULL DEFAULT '',
                sort_order INTEGER NOT NULL DEFAULT 100,
                is_system INTEGER NOT NULL DEFAULT 0 CHECK(is_system IN (0,1)),
                is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0,1)),
                created_at TEXT,
                created_by INTEGER,
                updated_at TEXT,
                updated_by INTEGER,
                deleted_at TEXT,
                deleted_by INTEGER
            );");

        var expCatCols = Query(c, "PRAGMA table_info(expense_categories)", r => S(r, 1));
        if (!expCatCols.Any(x => string.Equals(x, "direction", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE expense_categories ADD COLUMN direction TEXT NOT NULL DEFAULT 'OUT'");

        (string Code, string Dir, string Name, string Group, string Target, string Note, int Sort, int Sys)[] defaultCashCats =
        [
            // Danh mục Khoản Thu (IN) mặc định
            ("THU_DON_LAP", "IN", "Thu tiền khách hàng — Đơn hàng lắp đặt", "1. Thu bán hàng & Lắp đặt", "CUSTOMER", "Thu tiền lắp đặt thiết bị từ khách hàng / đại lý / HTX", 10, 1),
            ("THU_GIA_HAN", "IN", "Thu tiền gia hạn thuê bao / thiết bị", "2. Thu gia hạn & Dịch vụ", "CUSTOMER", "Thu phí gia hạn định vị / camera từ khách hàng", 20, 1),
            ("THU_BAN_LE_VT", "IN", "Thu bán lẻ thiết bị, SIM & vật tư", "1. Thu bán hàng & Lắp đặt", "CUSTOMER", "Thu tiền bán lẻ thiết bị, phụ kiện, SIM data", 30, 0),
            ("THU_DAT_COC", "IN", "Thu tiền đặt cọc đơn hàng / hợp đồng", "1. Thu bán hàng & Lắp đặt", "CUSTOMER", "Thu tiền khách hàng đặt cọc trước khi lắp đặt", 40, 0),
            ("THU_HOAN_NCC", "IN", "Thu hoàn tiền / chiết khấu từ Nhà cung cấp", "3. Thu hoàn ứng & Đối tác", "SUPPLIER", "Nhận tiền chiết khấu thương mại hoặc hoàn tiền từ Nhà cung cấp", 50, 0),
            ("THU_HOAN_UNG_NS", "IN", "Thu hoàn tạm ứng Kỹ thuật / Nhân sự", "3. Thu hoàn ứng & Đối tác", "INSTALLER", "Thu hồi tiền tạm ứng công tác / vật tư từ nhân sự", 60, 0),
            ("THU_PHI_TRA_HANG", "IN", "Phí trả hàng", "1. Thu bán hàng & Lắp đặt", "CUSTOMER", "Thu phí khách hàng đổi / trả lại hàng đã mua", 65, 0),
            ("THU_LECH_TRON_NHAP", "IN", "Chênh lệch làm tròn nhập hàng (Thu)", "4. Thu tài chính & Khác", "SUPPLIER", "Khoản chênh lệch làm tròn có lợi khi thanh toán nhập hàng NCC", 66, 0),
            ("THU_LECH_TRON_BAN", "IN", "Chênh lệch làm tròn bán hàng (Thu)", "4. Thu tài chính & Khác", "CUSTOMER", "Khoản chênh lệch làm tròn có lợi khi thu tiền bán hàng", 67, 0),
            ("THU_KHAC", "IN", "Khoản thu khác (Tùy chỉnh)", "4. Thu tài chính & Khác", "FREE", "Khoản thu phát sinh khác (lãi tiền gửi, thanh lý, thu khác...)", 70, 1),

            // Danh mục Khoản Chi (OUT) mặc định
            ("CHI_NCC", "OUT", "Chi trả tiền hàng Nhà cung cấp", "1. Giá vốn & Nhập hàng NCC", "SUPPLIER", "Thanh toán tiền nhập thiết bị / hàng hóa Nhà cung cấp", 10, 1),
            ("CHI_CONG_LAP", "OUT", "Chi công kỹ thuật / Đơn vị lắp đặt", "2. Bán hàng & Lắp đặt", "INSTALLER", "Thanh toán phụ cấp / công lắp đặt kỹ thuật", 20, 1),
            ("CHI_HOA_HONG", "OUT", "Chi hoa hồng Nhân viên bán hàng", "2. Bán hàng & Lắp đặt", "SELLER", "Thanh toán hoa hồng bán mới & gia hạn thiết bị", 30, 1),
            ("CHI_KH_HOAN_TIEN", "OUT", "Chi hoàn tiền / Chiết khấu Khách hàng & HTX", "2. Bán hàng & Lắp đặt", "CUSTOMER", "Hoàn tiền hoặc chi chiết khấu thương mại cho KH / Đại lý", 40, 0),
            ("CHI_SIM_SERVER", "OUT", "Chi cước SIM 4G / Máy chủ & Phần mềm GPS", "1. Giá vốn & Nhập hàng NCC", "SUPPLIER", "Thanh toán cước SIM Data 4G / duy trì hệ thống máy chủ", 50, 0),
            ("CHI_LUONG_THUONG", "OUT", "Chi lương, thưởng & phụ cấp nhân sự", "3. Nhân sự & Tiền lương", "INSTALLER", "Thanh toán lương, thưởng, phụ cấp nhân viên nội bộ", 60, 0),
            ("CHI_VAN_CHUYEN", "OUT", "Chi vận chuyển, gửi hàng & công tác phí", "2. Bán hàng & Lắp đặt", "FREE", "Chi phí gửi chành xe, chuyển phát nhanh, xăng xe đi lắp", 70, 0),
            ("CHI_BAO_HANH_VAT_TU", "OUT", "Chi vật tư phụ lắp đặt & sửa chữa bảo hành", "2. Bán hàng & Lắp đặt", "SUPPLIER", "Mua dây điện, rơ-le, băng keo, chi phí gửi bảo hành", 80, 0),
            ("CHI_VAN_PHONG", "OUT", "Chi văn phòng (Mặt bằng, Điện, Nước, Internet, VPP)", "4. Văn phòng & Quản lý", "FREE", "Thanh toán chi phí thuê mặt bằng, điện nước, văn phòng phẩm", 90, 0),
            ("CHI_THUE_XE", "OUT", "Thuê xe", "4. Văn phòng & Quản lý", "FREE", "Chi phí thuê xe đi công tác, vận chuyển, giao nhận thiết bị", 95, 0),
            ("CHI_XUAT_HUY_HANG", "OUT", "Xuất hủy hàng hóa", "1. Giá vốn & Nhập hàng NCC", "FREE", "Chi phí xử lý / xuất hủy hàng hóa hư hỏng không qua tồn kho", 96, 0),
            ("CHI_TIEP_KHACH_MKT", "OUT", "Chi tiếp khách, quảng cáo & chăm sóc Đại lý", "2. Bán hàng & Lắp đặt", "CUSTOMER", "Chi phí tiếp khách, hội nghị HTX, marketing", 100, 0),
            ("CHI_VOUCHER", "OUT", "Chi phí voucher", "2. Bán hàng & Lắp đặt", "CUSTOMER", "Chi phí tài trợ mã giảm giá / voucher khuyến mãi cho khách hàng", 102, 0),
            ("CHI_PHI_DTGH", "OUT", "Phí trả ĐTGH", "2. Bán hàng & Lắp đặt", "FREE", "Phí trả đối tác giao hàng / đơn vị vận chuyển thu hộ", 104, 0),
            ("CHI_THANH_TOAN_DIEM", "OUT", "Giá trị thanh toán bằng điểm", "2. Bán hàng & Lắp đặt", "CUSTOMER", "Giá trị quy đổi điểm thưởng khách hàng trừ vào thanh toán", 106, 0),
            ("CHI_THUE_PHI_NH", "OUT", "Chi thuế, lệ phí & phí giao dịch ngân hàng", "4. Văn phòng & Quản lý", "FREE", "Nộp thuế, lệ phí môn bài, phí chuyển khoản ngân hàng", 110, 0),
            ("CHI_LECH_TRON_NHAP", "OUT", "Chênh lệch làm tròn nhập hàng", "5. Chi phí Khác", "SUPPLIER", "Khoản chênh lệch làm tròn số tiền khi nhập hàng NCC", 114, 0),
            ("CHI_LECH_TRON_BAN", "OUT", "Chênh lệch làm tròn bán hàng", "5. Chi phí Khác", "CUSTOMER", "Khoản chênh lệch làm tròn số tiền khi bán hàng cho khách", 116, 0),
            ("CHI_KHAC", "OUT", "Khoản chi khác (Tùy chỉnh)", "5. Chi phí Khác", "FREE", "Chi phí phát sinh khác theo thực tế", 120, 1)
        ];
        foreach (var dc in defaultCashCats)
        {
            Exec(c, null, @"INSERT OR IGNORE INTO expense_categories(code,direction,name,group_name,target_entity,default_note,sort_order,is_system,is_active)
                VALUES($c,$dir,$n,$g,$t,$note,$sort,$sys,1)",
                ("$c", dc.Code), ("$dir", dc.Dir), ("$n", dc.Name), ("$g", dc.Group), ("$t", dc.Target), ("$note", dc.Note), ("$sort", dc.Sort), ("$sys", dc.Sys));
        }
        Exec(c, null, "UPDATE expense_categories SET direction='IN' WHERE code LIKE 'THU_%' AND COALESCE(direction,'OUT')<>'IN'");

        // Đảm bảo bảng Trả lại hàng bán (v7_sales_returns) và Xuất hủy hàng hóa (stock_writeoffs) luôn có sẵn trên DB đang chạy
        Exec(c, null, @"
            CREATE TABLE IF NOT EXISTS v7_sales_returns(
                id INTEGER PRIMARY KEY,
                return_code TEXT NOT NULL UNIQUE,
                order_id INTEGER NOT NULL REFERENCES v7_orders(id),
                order_line_id INTEGER NOT NULL REFERENCES v7_order_lines(id),
                customer_id INTEGER NOT NULL REFERENCES customers(id),
                product_id INTEGER NOT NULL REFERENCES products(id),
                warehouse_id INTEGER REFERENCES warehouses(id),
                stock_unit_id INTEGER REFERENCES stock_units(id),
                imei TEXT NOT NULL DEFAULT '',
                quantity INTEGER NOT NULL CHECK(quantity > 0),
                unit_sale_price_vnd INTEGER NOT NULL DEFAULT 0,
                return_amount_vnd INTEGER NOT NULL DEFAULT 0,
                unit_cost_vnd INTEGER NOT NULL DEFAULT 0,
                return_cogs_vnd INTEGER NOT NULL DEFAULT 0,
                return_fee_vnd INTEGER NOT NULL DEFAULT 0,
                restock_to_warehouse INTEGER NOT NULL DEFAULT 1,
                settlement_mode TEXT NOT NULL DEFAULT 'DEBT_OFFSET',
                refund_method TEXT NOT NULL DEFAULT 'CASH',
                refund_payment_id INTEGER REFERENCES payments(id),
                fee_payment_id INTEGER REFERENCES payments(id),
                invoice_id INTEGER REFERENCES invoices(id),
                invoice_offset_delta_vnd INTEGER NOT NULL DEFAULT 0,
                reason TEXT NOT NULL DEFAULT '',
                returned_at TEXT NOT NULL,
                created_at TEXT,
                created_by INTEGER,
                updated_at TEXT,
                updated_by INTEGER,
                deleted_at TEXT,
                deleted_by INTEGER
            );
            CREATE INDEX IF NOT EXISTS ix_v7_sales_returns_order ON v7_sales_returns(order_id, order_line_id);
            CREATE INDEX IF NOT EXISTS ix_v7_sales_returns_date ON v7_sales_returns(returned_at);

            CREATE TABLE IF NOT EXISTS stock_writeoffs(
                id INTEGER PRIMARY KEY,
                writeoff_code TEXT NOT NULL UNIQUE,
                warehouse_id INTEGER NOT NULL REFERENCES warehouses(id),
                product_id INTEGER NOT NULL REFERENCES products(id),
                is_serialized INTEGER NOT NULL DEFAULT 0,
                stock_unit_id INTEGER REFERENCES stock_units(id),
                imei TEXT NOT NULL DEFAULT '',
                quantity INTEGER NOT NULL CHECK(quantity > 0),
                unit_cost_vnd INTEGER NOT NULL DEFAULT 0,
                total_cost_vnd INTEGER NOT NULL DEFAULT 0,
                source_type TEXT NOT NULL DEFAULT 'MANUAL_SCRAP',
                stock_count_id INTEGER REFERENCES quantity_counts(id),
                reason TEXT NOT NULL DEFAULT '',
                occurred_at TEXT NOT NULL,
                created_at TEXT,
                created_by INTEGER,
                updated_at TEXT,
                updated_by INTEGER,
                deleted_at TEXT,
                deleted_by INTEGER
            );
            CREATE INDEX IF NOT EXISTS ix_stock_writeoffs_date ON stock_writeoffs(occurred_at);
            CREATE INDEX IF NOT EXISTS ix_stock_writeoffs_count ON stock_writeoffs(stock_count_id);");

        var payCols = Query(c, "PRAGMA table_info(payments)", r => S(r, 1));
        if (!payCols.Any(x => string.Equals(x, "expense_category_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE payments ADD COLUMN expense_category_id INTEGER REFERENCES expense_categories(id)");
        if (!payCols.Any(x => string.Equals(x, "supplier_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE payments ADD COLUMN supplier_id INTEGER REFERENCES suppliers(id)");
        if (!payCols.Any(x => string.Equals(x, "customer_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE payments ADD COLUMN customer_id INTEGER REFERENCES customers(id)");
        if (!payCols.Any(x => string.Equals(x, "seller_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE payments ADD COLUMN seller_id INTEGER REFERENCES v7_sellers(id)");
        if (!payCols.Any(x => string.Equals(x, "employee_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE payments ADD COLUMN employee_id INTEGER REFERENCES employees(id)");
        if (!payCols.Any(x => string.Equals(x, "v7_order_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE payments ADD COLUMN v7_order_id INTEGER REFERENCES v7_orders(id)");
        if (!payCols.Any(x => string.Equals(x, "payee_name", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE payments ADD COLUMN payee_name TEXT NOT NULL DEFAULT ''");
        if (!payCols.Any(x => string.Equals(x, "reference_doc", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE payments ADD COLUMN reference_doc TEXT NOT NULL DEFAULT ''");
        if (!payCols.Any(x => string.Equals(x, "is_locked", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE payments ADD COLUMN is_locked INTEGER NOT NULL DEFAULT 0");

        // Tự động map dữ liệu các Phiếu Thu (direction='IN') hiện có sang Quản lý Thu/Chi
        if (N(c, null, "SELECT COUNT(*) FROM payments WHERE direction='IN' AND expense_category_id IS NULL") > 0)
        {
            Exec(c, null, @"
                UPDATE payments
                SET expense_category_id = COALESCE(
                        (SELECT ec.id FROM payment_allocations pa
                         JOIN invoices i ON i.id=pa.invoice_id
                         JOIN expense_categories ec ON ec.code = CASE
                             WHEN i.invoice_type = 'RENEWAL' THEN 'THU_GIA_HAN'
                             WHEN i.invoice_type = 'SALE' THEN 'THU_DON_LAP'
                             ELSE 'THU_KHAC' END
                         WHERE pa.payment_id=payments.id LIMIT 1),
                        (SELECT ec2.id FROM expense_categories ec2
                         WHERE ec2.code = CASE
                             WHEN payments.notes LIKE '%gia hạn%' OR payments.notes LIKE '%Gia hạn%' THEN 'THU_GIA_HAN'
                             WHEN payments.notes LIKE '%Thu khách%' OR payments.notes LIKE '%công nợ%' OR payments.customer_id IS NOT NULL THEN 'THU_DON_LAP'
                             ELSE 'THU_KHAC' END LIMIT 1)
                    ),
                    customer_id = COALESCE(customer_id,
                        (SELECT i.customer_id FROM payment_allocations pa JOIN invoices i ON i.id=pa.invoice_id WHERE pa.payment_id=payments.id AND i.customer_id IS NOT NULL LIMIT 1)),
                    v7_order_id = COALESCE(v7_order_id,
                        (SELECT i.v7_order_id FROM payment_allocations pa JOIN invoices i ON i.id=pa.invoice_id WHERE pa.payment_id=payments.id AND i.v7_order_id IS NOT NULL LIMIT 1)),
                    payee_name = CASE WHEN COALESCE(payee_name,'')<>'' THEN payee_name ELSE COALESCE(
                        (SELECT COALESCE(cu.name, CASE WHEN INSTR(i.notes,' — ')>0 THEN SUBSTR(i.notes,1,INSTR(i.notes,' — ')-1) ELSE i.notes END, '')
                         FROM payment_allocations pa JOIN invoices i ON i.id=pa.invoice_id
                         LEFT JOIN customers cu ON cu.id=i.customer_id
                         WHERE pa.payment_id=payments.id LIMIT 1), '') END,
                    reference_doc = CASE WHEN COALESCE(reference_doc,'')<>'' THEN reference_doc ELSE COALESCE(
                        (SELECT i.invoice_no FROM payment_allocations pa JOIN invoices i ON i.id=pa.invoice_id WHERE pa.payment_id=payments.id LIMIT 1), '') END,
                    notes = CASE WHEN COALESCE(notes,'')<>'' THEN notes ELSE COALESCE(
                        (SELECT 'Thu thanh toán chứng từ ' || i.invoice_no || CASE WHEN COALESCE(i.notes,'')<>'' THEN ' (' || i.notes || ')' ELSE '' END
                         FROM payment_allocations pa JOIN invoices i ON i.id=pa.invoice_id WHERE pa.payment_id=payments.id LIMIT 1), '') END
                WHERE direction='IN' AND expense_category_id IS NULL;");
        }

        // Tự động map dữ liệu các Phiếu Chi (direction='OUT') hiện có sang Quản lý Thu/Chi
        if (N(c, null, "SELECT COUNT(*) FROM payments WHERE direction='OUT' AND expense_category_id IS NULL") > 0)
        {
            var ordColsForPay = Query(c, "PRAGMA table_info(v7_orders)", r => S(r, 1));
            var empSubquery = ordColsForPay.Any(x => string.Equals(x, "installer_employee_id", StringComparison.OrdinalIgnoreCase))
                ? "(SELECT o.installer_employee_id FROM payment_allocations pa JOIN invoices i ON i.id=pa.invoice_id JOIN v7_orders o ON o.id=i.v7_order_id WHERE pa.payment_id=payments.id AND o.installer_employee_id IS NOT NULL LIMIT 1)"
                : "NULL";

            Exec(c, null, $@"
                UPDATE payments
                SET expense_category_id = COALESCE(
                        (SELECT ec.id FROM payment_allocations pa
                         JOIN invoices i ON i.id=pa.invoice_id
                         JOIN expense_categories ec ON ec.code = CASE
                             WHEN i.invoice_type IN ('PURCHASE','SUPPLIER') THEN 'CHI_NCC'
                             WHEN i.invoice_type = 'SERVICE' THEN 'CHI_CONG_LAP'
                             WHEN i.invoice_type = 'COMMISSION' THEN 'CHI_HOA_HONG'
                             ELSE 'CHI_KHAC' END
                         WHERE pa.payment_id=payments.id LIMIT 1),
                        (SELECT ec2.id FROM expense_categories ec2
                         WHERE ec2.code = CASE
                             WHEN payments.notes LIKE '%NCC%' OR payments.notes LIKE '%Nhập hàng%' THEN 'CHI_NCC'
                             WHEN payments.notes LIKE '%hoa hồng%' THEN 'CHI_HOA_HONG'
                             WHEN payments.notes LIKE '%kỹ thuật%' OR payments.notes LIKE '%công lắp%' THEN 'CHI_CONG_LAP'
                             ELSE 'CHI_KHAC' END LIMIT 1)
                    ),
                    supplier_id = COALESCE(supplier_id,
                        (SELECT i.supplier_id FROM payment_allocations pa JOIN invoices i ON i.id=pa.invoice_id WHERE pa.payment_id=payments.id AND i.supplier_id IS NOT NULL LIMIT 1)),
                    v7_order_id = COALESCE(v7_order_id,
                        (SELECT i.v7_order_id FROM payment_allocations pa JOIN invoices i ON i.id=pa.invoice_id WHERE pa.payment_id=payments.id AND i.v7_order_id IS NOT NULL LIMIT 1)),
                    employee_id = COALESCE(employee_id, {empSubquery}),
                    payee_name = CASE WHEN COALESCE(payee_name,'')<>'' THEN payee_name ELSE COALESCE(
                        (SELECT COALESCE(s.name, o.installer, CASE WHEN INSTR(i.notes,' — ')>0 THEN SUBSTR(i.notes,1,INSTR(i.notes,' — ')-1) ELSE i.notes END, '')
                         FROM payment_allocations pa JOIN invoices i ON i.id=pa.invoice_id
                         LEFT JOIN suppliers s ON s.id=i.supplier_id
                         LEFT JOIN v7_orders o ON o.id=i.v7_order_id
                         WHERE pa.payment_id=payments.id LIMIT 1), '') END,
                    reference_doc = CASE WHEN COALESCE(reference_doc,'')<>'' THEN reference_doc ELSE COALESCE(
                        (SELECT i.invoice_no FROM payment_allocations pa JOIN invoices i ON i.id=pa.invoice_id WHERE pa.payment_id=payments.id LIMIT 1), '') END,
                    notes = CASE WHEN COALESCE(notes,'')<>'' THEN notes ELSE COALESCE(
                        (SELECT 'Chi thanh toán chứng từ ' || i.invoice_no || CASE WHEN COALESCE(i.notes,'')<>'' THEN ' (' || i.notes || ')' ELSE '' END
                         FROM payment_allocations pa JOIN invoices i ON i.id=pa.invoice_id WHERE pa.payment_id=payments.id LIMIT 1), '') END
                WHERE direction='OUT' AND expense_category_id IS NULL;");
        }

        var actCols = Query(c, "PRAGMA table_info(activations)", r => S(r, 1));
        if (!actCols.Any(x => string.Equals(x, "seller_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN seller_id INTEGER REFERENCES v7_sellers(id)");
        if (!actCols.Any(x => string.Equals(x, "is_pre_declared", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN is_pre_declared INTEGER NOT NULL DEFAULT 0");
        if (!actCols.Any(x => string.Equals(x, "device_type_label", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN device_type_label TEXT NOT NULL DEFAULT ''");
        if (!actCols.Any(x => string.Equals(x, "agency_name", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN agency_name TEXT NOT NULL DEFAULT ''");
        if (!actCols.Any(x => string.Equals(x, "owner_name", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN owner_name TEXT NOT NULL DEFAULT ''");
        if (!actCols.Any(x => string.Equals(x, "owner_phone", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN owner_phone TEXT NOT NULL DEFAULT ''");
        if (!actCols.Any(x => string.Equals(x, "last_renewed_at", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN last_renewed_at TEXT NOT NULL DEFAULT ''");
        if (!actCols.Any(x => string.Equals(x, "renewal_count", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN renewal_count INTEGER NOT NULL DEFAULT 0");
        if (!actCols.Any(x => string.Equals(x, "deleted_summary", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN deleted_summary TEXT NOT NULL DEFAULT ''");

        Exec(c, null, @"
            CREATE TABLE IF NOT EXISTS renewal_cancel_reasons(
              id INTEGER PRIMARY KEY,
              code TEXT NOT NULL DEFAULT '',
              name TEXT NOT NULL,
              description TEXT NOT NULL DEFAULT '',
              sort_order INTEGER NOT NULL DEFAULT 10,
              is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0,1))
            );
            CREATE TABLE IF NOT EXISTS renewal_cancellation_logs(
              id INTEGER PRIMARY KEY,
              activation_id INTEGER NOT NULL REFERENCES activations(id) ON DELETE CASCADE,
              action TEXT NOT NULL DEFAULT 'CANCEL',
              reason_id INTEGER REFERENCES renewal_cancel_reasons(id),
              reason_text TEXT NOT NULL DEFAULT '',
              note TEXT NOT NULL DEFAULT '',
              occurred_at TEXT NOT NULL DEFAULT (datetime('now','+7 hours')),
              actor_user_id INTEGER REFERENCES app_users(id)
            );
            CREATE INDEX IF NOT EXISTS ix_renewal_cancel_logs_act ON renewal_cancellation_logs(activation_id, id DESC);
        ");

        if (!actCols.Any(x => string.Equals(x, "is_renewal_cancelled", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN is_renewal_cancelled INTEGER NOT NULL DEFAULT 0");
        if (!actCols.Any(x => string.Equals(x, "cancel_reason_id", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN cancel_reason_id INTEGER REFERENCES renewal_cancel_reasons(id)");
        if (!actCols.Any(x => string.Equals(x, "cancel_reason", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN cancel_reason TEXT NOT NULL DEFAULT ''");
        if (!actCols.Any(x => string.Equals(x, "cancelled_renewal_at", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN cancelled_renewal_at TEXT NOT NULL DEFAULT ''");
        if (!actCols.Any(x => string.Equals(x, "cancelled_renewal_by", StringComparison.OrdinalIgnoreCase)))
            Exec(c, null, "ALTER TABLE activations ADD COLUMN cancelled_renewal_by INTEGER REFERENCES app_users(id)");

        if (N(c, null, "SELECT COUNT(*) FROM renewal_cancel_reasons") == 0)
        {
            (string Code, string Name, string Desc, int Order)[] defaultReasons =
            [
                ("LY_DO_01", "Xe đã bán / Sang tên đổi chủ", "Khách hàng đã bán xe hoặc chuyển nhượng phương tiện cho chủ mới", 10),
                ("LY_DO_02", "Xe ngưng hoạt động / Thanh lý xe", "Phương tiện tạm ngưng kinh doanh vận tải hoặc thanh lý", 20),
                ("LY_DO_03", "Khách chuyển sang đơn vị cung cấp khác", "Khách hàng chuyển dùng thiết bị / dịch vụ của đơn vị khác", 30),
                ("LY_DO_04", "Thiết bị hư hỏng / Tháo thiết bị", "Thiết bị hỏng không sửa chữa hoặc khách yêu cầu tháo thiết bị", 40),
                ("LY_DO_05", "Khách không liên lạc được / Từ chối gia hạn", "Liên hệ nhiều lần không phản hồi hoặc khách từ chối gia hạn", 50),
                ("LY_DO_06", "Thay thế sang thiết bị / IMEI mới", "Phương tiện đã lắp thiết bị IMEI mới thay thế thiết bị cũ", 60)
            ];
            foreach (var dr in defaultReasons)
            {
                Exec(c, null, @"INSERT INTO renewal_cancel_reasons(code,name,description,sort_order,is_active)
                    VALUES($c,$n,$d,$s,1)",
                    ("$c", dr.Code), ("$n", dr.Name), ("$d", dr.Desc), ("$s", dr.Order));
            }
        }

        var prodCols = Query(c, "PRAGMA table_info(products)", r => S(r, 1));
        if (!prodCols.Any(x => string.Equals(x, "standard_price_vnd", StringComparison.OrdinalIgnoreCase)))
        {
            Exec(c, null, "ALTER TABLE products ADD COLUMN standard_price_vnd INTEGER NOT NULL DEFAULT 0");
            var gpCols = Query(c, "PRAGMA table_info(v7_group_prices)", r => S(r, 1));
            if (gpCols.Any(x => string.Equals(x, "deleted_at", StringComparison.OrdinalIgnoreCase)))
            {
                // Khởi tạo một lần giá bán khai báo mặc định từ nhóm Khách lẻ (RETAIL) nếu có
                Exec(c, null, @"
                    UPDATE products
                    SET standard_price_vnd = COALESCE((
                        SELECT CASE WHEN gp.installed_price_vnd > 0 THEN gp.installed_price_vnd ELSE gp.standard_price_vnd END
                        FROM v7_group_prices gp
                        JOIN customer_groups cg ON cg.id = gp.group_id
                        WHERE gp.product_id = products.id
                          AND gp.deleted_at IS NULL
                          AND UPPER(COALESCE(cg.code,'')) = 'RETAIL'
                        ORDER BY gp.effective_from DESC, gp.id DESC
                        LIMIT 1
                    ), 0)
                    WHERE standard_price_vnd = 0");
            }
        }

        var sgCols = Query(c, "PRAGMA table_info(supplier_groups)", r => S(r, 1));
        GroupPriceResolver.EnsureRenewalSupplierSchema(c, null);
        if (sgCols.Any(x => string.Equals(x, "deleted_at", StringComparison.OrdinalIgnoreCase)))
        {
            // Tự động đồng bộ Nhóm NCC -> Đơn vị NCC nếu nhóm đã khai báo bảng giá nhưng chưa tạo dòng trong suppliers
            var missingSupGroups = Query(c, @"SELECT sg.id, sg.code, sg.name FROM supplier_groups sg
                WHERE sg.deleted_at IS NULL AND sg.code <> 'DEFAULT'
                  AND NOT EXISTS (SELECT 1 FROM suppliers s WHERE s.group_id=sg.id AND s.deleted_at IS NULL)",
                r => (Id: L(r, 0), Code: S(r, 1), Name: S(r, 2)));
            foreach (var grp in missingSupGroups)
            {
                var nextNo = N(c, null, "SELECT COALESCE(MAX(id),0)+1 FROM suppliers");
                var supCode = $"NCC{nextNo:D5}";
                while (N(c, null, "SELECT COUNT(*) FROM suppliers WHERE code=$c", ("$c", supCode)) > 0)
                {
                    nextNo++;
                    supCode = $"NCC{nextNo:D5}";
                }
                Exec(c, null, "INSERT INTO suppliers(code,name,group_id,phone,tax_code) VALUES($c,$n,$g,'','')",
                    ("$c", supCode), ("$n", grp.Name), ("$g", grp.Id));
            }

            // Đồng bộ giá vốn mặc định từ bảng giá nhóm NCC về bảng products khi chưa khai báo
            Exec(c, null, @"UPDATE products SET base_cost_vnd = COALESCE(
                (SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp WHERE gp.product_id=products.id AND gp.deleted_at IS NULL AND gp.unit_cost_vnd>0 ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1),
                base_cost_vnd)
                WHERE base_cost_vnd = 0 AND EXISTS (SELECT 1 FROM v7_supplier_group_prices gp WHERE gp.product_id=products.id AND gp.deleted_at IS NULL AND gp.unit_cost_vnd>0)");

            // Dọn các chứng từ công nợ PURCHASE phát sinh nhầm từ nguồn "Thiết bị hoàn trả - đã kích hoạt" (HOANTRA)
            CleanupReturnedDevicePurchaseInvoices(c, null);
            // Đồng bộ chuẩn Công nợ Nhà cung cấp theo đúng Tồn kho thực tế (tách biệt hoàn toàn khỏi danh sách TB khách hàng)
            SyncSupplierStockDebtBaseline(c, null);
            // Đồng bộ công nợ chi tiết khách hàng Tháng 09/2026 & Tháng 10/2026 và dọn các chứng từ gộp giả định
            CustomerDebtOct2026Seeder.EnsureSeeded(c, null, v => ActorId = v, () => ActorId);
            // Đồng bộ chi tiết công nợ Nhà cung cấp NCC Nasa kỳ Tháng 10/2026 (còn nợ 62,680,000 ₫)
            SupplierDebtNasaOct2026Seeder.EnsureSeeded(c, null, v => ActorId = v, () => ActorId);
            // Đối soát tồn kho cũ đầu kỳ (= 0 ₫), bổ sung CN T10 (TDC 51.5tr, Xanh GPS 84.05tr) & khôi phục các đơn nhập kho T11 (Nasa 60 ĐV + TDC 4 phiếu)
            SupplierDebtReconcileNov2026Seeder.EnsureSeeded(c, null, v => ActorId = v, () => ActorId);
            // Mở khóa toàn bộ các thiết bị khách hàng bị gắn trạng thái DISABLED (Khoá do quá hạn từ file import gốc) để cho phép gia hạn bình thường
            UnlockImportedLockedDevices(c, null);
            // Đồng bộ lại các đợt gia hạn chưa chốt số bị áp nhầm giá Khách lẻ/Doanh nghiệp (960k) về đúng giá Nhóm con HTX (740k / 540k)
            ReconcileUnlockedSubgroupRenewals(c, null);
            // Chuẩn hóa Bảng giá Khách hàng, Nhóm giá con HTX (HTX Lâm Minh -> Nhóm giá 3, dọn nhóm thừa NHOM-07, gom đủ 3 cột giá trên dòng thiết bị)
            NormalizeCustomerGroupsAndDevicePrices(c, null);
        }
    }

    private void NormalizeCustomerGroupsAndDevicePrices(SqliteConnection c, SqliteTransaction? t)
    {
        var cgCols = QueryAny(c, t, "PRAGMA table_info(customer_groups)", r => S(r, 1));
        var gpCols = QueryAny(c, t, "PRAGMA table_info(v7_group_prices)", r => S(r, 1));
        if (!cgCols.Any(x => string.Equals(x, "deleted_at", StringComparison.OrdinalIgnoreCase)) ||
            !gpCols.Any(x => string.Equals(x, "deleted_at", StringComparison.OrdinalIgnoreCase)))
            return;

        var prevActor = ActorId;
        var devId = N(c, t, "SELECT COALESCE((SELECT id FROM app_users WHERE LOWER(username)='vanlt_it' LIMIT 1), 0)");
        try
        {
            if (devId > 0) ActorId = devId;

            // 1. Dọn nhóm thừa "Gía 1" (NHOM-07) nếu không có khách hàng và không có bảng giá
            var junkGroupId = N(c, t, @"SELECT COALESCE((
                SELECT cg.id FROM customer_groups cg
                WHERE UPPER(COALESCE(cg.code,''))='NHOM-07'
                  AND cg.deleted_at IS NULL
                  AND NOT EXISTS (SELECT 1 FROM customers cu WHERE (cu.group_id=cg.id OR cu.sub_group_id=cg.id) AND cu.deleted_at IS NULL)
                  AND NOT EXISTS (SELECT 1 FROM v7_group_prices gp WHERE gp.group_id=cg.id AND gp.deleted_at IS NULL)
                LIMIT 1), 0)");
            if (junkGroupId > 0)
            {
                var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                Exec(c, t, "UPDATE customer_groups SET deleted_at=$now WHERE id=$id", ("$now", nowIso), ("$id", junkGroupId));
            }

            // 2. Chuyển HTX Lâm Minh (KH00021) sang đúng Nhóm Đại lý / HTX + Nhóm giá 3 (DL-NHOM-3)
            var agencyGroupId = N(c, t, "SELECT COALESCE((SELECT id FROM customer_groups WHERE UPPER(code)='AGENCY' AND deleted_at IS NULL LIMIT 1), 0)");
            var subGroup1Id = N(c, t, "SELECT COALESCE((SELECT id FROM customer_groups WHERE UPPER(code)='DL-NHOM-1' AND deleted_at IS NULL LIMIT 1), 0)");
            var subGroup3Id = N(c, t, "SELECT COALESCE((SELECT id FROM customer_groups WHERE UPPER(code)='DL-NHOM-3' AND deleted_at IS NULL LIMIT 1), 0)");
            var retailGroupId = N(c, t, "SELECT COALESCE((SELECT id FROM customer_groups WHERE UPPER(code)='RETAIL' AND deleted_at IS NULL LIMIT 1), 0)");
            var b2bGroupId = N(c, t, "SELECT COALESCE((SELECT id FROM customer_groups WHERE UPPER(code)='B2B' AND deleted_at IS NULL LIMIT 1), 0)");

            if (agencyGroupId > 0 && subGroup3Id > 0 && retailGroupId > 0)
            {
                Exec(c, t, @"UPDATE customers
                    SET group_id = $agency, sub_group_id = $sub3
                    WHERE (UPPER(code)='KH00021' OR LOWER(name) LIKE '%htx lâm minh%')
                      AND group_id = $retail AND sub_group_id IS NULL AND deleted_at IS NULL",
                    ("$agency", agencyGroupId), ("$sub3", subGroup3Id), ("$retail", retailGroupId));
            }

            // 3. Gom đủ 3 mức giá (Thương mại · Có lắp · Gia hạn 12T) lên trực tiếp dòng Thiết bị cho từng Nhóm KH & Nhóm giá con HTX
            void EnsureGroupDevicePrice(long grpId, string sku, long stdPrice, long instPrice, long renPrice)
            {
                if (grpId <= 0) return;
                var prodId = N(c, t, "SELECT COALESCE((SELECT id FROM products WHERE UPPER(sku)=UPPER($s) AND deleted_at IS NULL LIMIT 1), 0)", ("$s", sku));
                if (prodId <= 0) return;

                var existingId = N(c, t, "SELECT COALESCE((SELECT id FROM v7_group_prices WHERE group_id=$g AND product_id=$p AND deleted_at IS NULL ORDER BY effective_from DESC, id DESC LIMIT 1), 0)",
                    ("$g", grpId), ("$p", prodId));
                if (existingId == 0)
                {
                    Exec(c, t, @"INSERT INTO v7_group_prices(group_id,product_id,standard_price_vnd,installed_price_vnd,renewal_price_vnd,effective_from)
                        VALUES($g,$p,$std,$inst,$ren,'2025-01-01')",
                        ("$g", grpId), ("$p", prodId), ("$std", stdPrice), ("$inst", instPrice), ("$ren", renPrice));
                }
            }

            // Bổ sung SP000001 (Định vị Xanh GPS) đầy đủ 3 cột cho Nhóm cha Đại lý/HTX, Nhóm giá 1 (740k) và Nhóm giá 3 (960k)
            EnsureGroupDevicePrice(agencyGroupId, "SP000001", 750_000, 900_000, 540_000);
            EnsureGroupDevicePrice(subGroup1Id, "SP000001", 750_000, 900_000, 740_000);
            EnsureGroupDevicePrice(subGroup3Id, "SP000001", 750_000, 900_000, 960_000);

            // Chuẩn hóa SP000019 (Nasa GPS 4G nano) ở nhóm Đại lý/HTX: nếu Giá có lắp đang bằng Giá thương mại (620k) -> nâng Giá có lắp = 700k (khớp DX00002)
            if (agencyGroupId > 0)
            {
                Exec(c, t, @"UPDATE v7_group_prices
                    SET installed_price_vnd = 700000
                    WHERE group_id = $g
                      AND product_id IN (SELECT id FROM products WHERE UPPER(sku)='SP000019' AND deleted_at IS NULL)
                      AND standard_price_vnd = 620000 AND installed_price_vnd = 620000 AND deleted_at IS NULL",
                    ("$g", agencyGroupId));
            }

            // Chuẩn hóa Thẻ lái xe ở nhóm Doanh nghiệp (B2B): điền Giá thương mại = 100k khi đang = 0 mà Giá lắp = 100k
            if (b2bGroupId > 0)
            {
                Exec(c, t, @"UPDATE v7_group_prices
                    SET standard_price_vnd = installed_price_vnd
                    WHERE group_id = $g
                      AND product_id IN (SELECT id FROM products WHERE UPPER(sku) IN ('SP000034','SP000061') AND deleted_at IS NULL)
                      AND standard_price_vnd = 0 AND installed_price_vnd > 0 AND deleted_at IS NULL",
                    ("$g", b2bGroupId));
            }

            // Chuẩn hóa MGPS Biển trắng (SP000006) nhóm Khách lẻ (RETAIL): khớp Giá gia hạn 800.000 ₫ với DX00021 & giá gốc sản phẩm
            if (retailGroupId > 0)
            {
                Exec(c, t, @"UPDATE v7_group_prices
                    SET renewal_price_vnd = 800000
                    WHERE group_id = $g
                      AND product_id IN (SELECT id FROM products WHERE UPPER(sku)='SP000006' AND deleted_at IS NULL)
                      AND renewal_price_vnd = 960000 AND deleted_at IS NULL",
                    ("$g", retailGroupId));
            }

            // Đảm bảo Cam AI 4CH (CAM4CH) có giá bán/gia hạn khai báo gốc chuẩn khi chưa khai báo riêng từng nhóm
            Exec(c, t, @"UPDATE products
                SET standard_price_vnd = CASE WHEN COALESCE(standard_price_vnd,0)=0 THEN 5600000 ELSE standard_price_vnd END,
                    renewal_fee_vnd = CASE WHEN COALESCE(renewal_fee_vnd,0)=0 THEN 1980000 ELSE renewal_fee_vnd END
                WHERE UPPER(sku)='CAM4CH' AND deleted_at IS NULL AND (COALESCE(standard_price_vnd,0)=0 OR COALESCE(renewal_fee_vnd,0)=0)");
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    private void ReconcileUnlockedSubgroupRenewals(SqliteConnection c, SqliteTransaction? t)
    {
        var candidates = QueryAny(c, t, @"
            SELECT r.id, r.amount_vnd, a.customer_id, a.product_id, r.renewed_at
            FROM renewals r
            JOIN activations a ON a.id = r.activation_id
            JOIN customers cu ON cu.id = a.customer_id
            WHERE r.deleted_at IS NULL
              AND r.is_locked = 0
              AND cu.sub_group_id IS NOT NULL
              AND r.renewed_at = '2026-11-21'
              AND r.amount_vnd = 960000
              AND NOT EXISTS (
                  SELECT 1 FROM invoices i
                  WHERE i.renewal_id = r.id
                    AND i.deleted_at IS NULL
                    AND (COALESCE(i.is_locked,0) = 1 OR EXISTS (
                        SELECT 1 FROM payment_allocations pa WHERE pa.invoice_id = i.id AND pa.deleted_at IS NULL
                    ))
              )",
            r => (Id: L(r, 0), CurAmt: L(r, 1), CustId: L(r, 2), ProdId: L(r, 3), RenAt: S(r, 4)));

        if (candidates.Count == 0)
            return;

        var prevActor = ActorId;
        var devId = N(c, t, "SELECT COALESCE((SELECT id FROM app_users WHERE LOWER(username)='vanlt_it' LIMIT 1), 0)");
        try
        {
            if (devId > 0) ActorId = devId;
            foreach (var item in candidates)
            {
                DateTime? atDt = DateTime.TryParse(item.RenAt, out var parsed) ? parsed : null;
                var expected = GroupPriceResolver.ResolveRenewalPrice(c, t, item.CustId, item.ProdId, atDt);
                if (expected <= 0 || expected == item.CurAmt)
                    continue;

                Exec(c, t, "UPDATE renewals SET amount_vnd = $amt WHERE id = $id", ("$amt", expected), ("$id", item.Id));
                var invIds = QueryAny(c, t, "SELECT id FROM invoices WHERE renewal_id = $r AND deleted_at IS NULL", r => L(r, 0), ("$r", item.Id));
                foreach (var invId in invIds)
                {
                    Exec(c, t, "UPDATE invoices SET amount_vnd = $amt WHERE id = $id", ("$amt", expected), ("$id", invId));
                    Exec(c, t, "UPDATE invoice_lines SET unit_price_vnd = $amt WHERE invoice_id = $id AND deleted_at IS NULL", ("$amt", expected), ("$id", invId));
                }
            }
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    private void UnlockImportedLockedDevices(SqliteConnection c, SqliteTransaction? t)
    {
        var lockedImportedCount = N(c, t, @"
            SELECT COUNT(*) FROM activations
            WHERE status='DISABLED' AND COALESCE(is_pre_declared,0)=0 AND deleted_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM audit_logs al WHERE al.action='LOCK_DEVICE' AND al.entity_id=activations.id)");
        if (lockedImportedCount <= 0)
            return;

        var prevActor = ActorId;
        var devId = N(c, t, "SELECT COALESCE((SELECT id FROM app_users WHERE LOWER(username)='vanlt_it' LIMIT 1), 0)");
        try
        {
            if (devId > 0) ActorId = devId;
            Exec(c, t, @"
                UPDATE activations
                SET status = 'ACTIVE',
                    updated_at = datetime('now')
                WHERE status = 'DISABLED'
                  AND COALESCE(is_pre_declared,0) = 0
                  AND deleted_at IS NULL
                  AND NOT EXISTS (SELECT 1 FROM audit_logs al WHERE al.action='LOCK_DEVICE' AND al.entity_id=activations.id)");
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    private void CleanupReturnedDevicePurchaseInvoices(SqliteConnection c, SqliteTransaction? t)
    {
        var prevActor = ActorId;
        var devId = N(c, t, "SELECT COALESCE((SELECT id FROM app_users WHERE LOWER(username)='vanlt_it' LIMIT 1), 0)");
        try
        {
            if (devId > 0) ActorId = devId;

            Exec(c, t, @"UPDATE inventory_transaction_lines SET unit_cost_snapshot_vnd = 0
                WHERE unit_cost_snapshot_vnd <> 0
                  AND stock_unit_id IN (
                    SELECT u.id FROM stock_units u
                    JOIN suppliers s ON s.id=u.supplier_id
                    LEFT JOIN supplier_groups sg ON sg.id=s.group_id
                    WHERE UPPER(COALESCE(sg.code,''))='HOANTRA'
                       OR LOWER(COALESCE(s.name,'')) LIKE '%hoàn trả%'
                       OR LOWER(COALESCE(sg.name,'')) LIKE '%hoàn trả%'
                )");

            Exec(c, t, @"UPDATE inventory_transactions
                SET notes = 'Nhập kho thiết bị hoàn trả - đã kích hoạt (Không tính công nợ)'
                WHERE movement_type = 'RECEIVE'
                  AND COALESCE(notes, '') = 'Nhập kho IMEI'
                  AND EXISTS (
                    SELECT 1 FROM inventory_transaction_lines tl
                    JOIN stock_units u ON u.id = tl.stock_unit_id
                    JOIN suppliers s ON s.id = u.supplier_id
                    LEFT JOIN supplier_groups sg ON sg.id = s.group_id
                    WHERE tl.transaction_id = inventory_transactions.id
                      AND (UPPER(COALESCE(sg.code,''))='HOANTRA'
                           OR LOWER(COALESCE(s.name,'')) LIKE '%hoàn trả%'
                           OR LOWER(COALESCE(sg.name,'')) LIKE '%hoàn trả%')
                  )");

            const string targetInvSql = @"
                SELECT i.id FROM invoices i
                JOIN suppliers s ON s.id=i.supplier_id
                LEFT JOIN supplier_groups sg ON sg.id=s.group_id
                WHERE i.invoice_type IN ('PURCHASE','SUPPLIER')
                  AND (UPPER(COALESCE(sg.code,''))='HOANTRA'
                       OR LOWER(COALESCE(s.name,'')) LIKE '%hoàn trả%'
                       OR LOWER(COALESCE(sg.name,'')) LIKE '%hoàn trả%')
                  AND NOT EXISTS (SELECT 1 FROM payment_allocations pa WHERE pa.invoice_id=i.id AND pa.deleted_at IS NULL)";

            if (devId > 0)
            {
                Exec(c, t, $"DELETE FROM invoice_lines WHERE invoice_id IN ({targetInvSql})");
                Exec(c, t, $"DELETE FROM invoices WHERE id IN ({targetInvSql})");
                // Dọn cứng các nhóm khách hàng test từng xóa bởi tài khoản ẩn trước khi nâng cấp hard-delete
                if (N(c, t, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='v7_group_campaigns'") > 0)
                {
                    Exec(c, t, @"DELETE FROM customer_groups
                        WHERE deleted_at IS NOT NULL AND deleted_by IS NULL AND parent_id IS NOT NULL
                          AND NOT EXISTS (SELECT 1 FROM customers cu WHERE cu.group_id=customer_groups.id OR cu.sub_group_id=customer_groups.id)
                          AND NOT EXISTS (SELECT 1 FROM v7_group_prices gp WHERE gp.group_id=customer_groups.id)
                          AND NOT EXISTS (SELECT 1 FROM v7_group_campaigns gc WHERE gc.group_id=customer_groups.id)");
                    Exec(c, t, @"DELETE FROM customer_groups
                        WHERE deleted_at IS NOT NULL AND deleted_by IS NULL AND parent_id IS NULL
                          AND NOT EXISTS (SELECT 1 FROM customer_groups ch WHERE ch.parent_id=customer_groups.id)
                          AND NOT EXISTS (SELECT 1 FROM customers cu WHERE cu.group_id=customer_groups.id OR cu.sub_group_id=customer_groups.id)
                          AND NOT EXISTS (SELECT 1 FROM v7_group_prices gp WHERE gp.group_id=customer_groups.id)
                          AND NOT EXISTS (SELECT 1 FROM v7_group_campaigns gc WHERE gc.group_id=customer_groups.id)");
                }
            }
            else
            {
                Exec(c, t, $"UPDATE invoice_lines SET deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE deleted_at IS NULL AND invoice_id IN ({targetInvSql})");
                Exec(c, t, $"UPDATE invoices SET status='VOID', deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE deleted_at IS NULL AND id IN ({targetInvSql})");
            }
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    private static List<T> QueryAny<T>(SqliteConnection c, SqliteTransaction? t, string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        using var cmd = Cmd(c, t, sql, args);
        using var reader = cmd.ExecuteReader();
        var result = new List<T>();
        while (reader.Read()) result.Add(map(reader));
        return result;
    }

    /// <summary>
    /// Chuẩn hóa Công nợ Nhà cung cấp theo đúng Tồn kho thực tế hiện tại (loại bỏ hoàn toàn các chứng từ PURCHASE
    /// từng cộng nhầm thiết bị INSTALLED từ file thiết bị khách hàng & loại trừ Thiết bị hoàn trả HOANTRA).
    /// </summary>
    private void SyncSupplierStockDebtBaseline(SqliteConnection c, SqliteTransaction? t)
    {
        var prevActor = ActorId;
        var devId = N(c, t, "SELECT COALESCE((SELECT id FROM app_users WHERE LOWER(username)='vanlt_it' LIMIT 1), 0)");
        try
        {
            if (devId > 0) ActorId = devId;

            // Tồn kho cũ đầu kỳ (NK-NCC00001..5-TONKHO) đã tất toán & chốt số đưa về 0; công nợ T10 & các phiếu nhập kho T11 được tách riêng độc lập
            Exec(c, t, @"
                UPDATE invoices
                SET status = 'PAID',
                    is_locked = 1,
                    locked_at = COALESCE(NULLIF(locked_at,''), datetime('now','+7 hours')),
                    notes = REPLACE(notes, 'Công nợ Nhà cung cấp theo Tồn kho thực tế', 'Tồn kho cũ đầu kỳ — Đã tất toán & chốt số đưa về 0')
                WHERE invoice_no IN ('NK-NCC00001-TONKHO', 'NK-NCC00002-TONKHO', 'NK-NCC00003-TONKHO', 'NK-NCC00005-TONKHO')
                  AND deleted_at IS NULL
                  AND (status <> 'PAID' OR COALESCE(is_locked, 0) = 0)");

            // Chỉ thực thi chuyển đổi chuẩn một lần khi còn tồn tại chứng từ gộp cũ bị cộng lẫn thiết bị khách hàng
            var hasLegacyInflatedPurchase = N(c, t, @"
                SELECT COUNT(*) FROM invoices
                WHERE invoice_type IN ('PURCHASE','SUPPLIER')
                  AND deleted_at IS NULL
                  AND notes LIKE 'Công nợ nhập hàng / tồn kho NCC (%'") > 0;
            if (!hasLegacyInflatedPurchase)
                return;

            // 1. Gỡ liên kết supplier_id trên các thiết bị INSTALLED được import từ file thiết bị khách hàng (không qua phiếu kho)
            Exec(c, t, @"
                UPDATE stock_units
                SET supplier_id = NULL
                WHERE status = 'INSTALLED'
                  AND supplier_id IS NOT NULL
                  AND NOT EXISTS (
                      SELECT 1 FROM inventory_transaction_lines itl
                      WHERE itl.stock_unit_id = stock_units.id
                  )");

            // 2. Chỉ xóa các chứng từ gộp tự động từng cộng lẫn thiết bị khách hàng (tuyệt đối KHÔNG xóa phiếu nhập kho thực tế hay công nợ kỳ trước)
            const string oldUnpaidPurchaseSql = @"
                SELECT i.id FROM invoices i
                WHERE i.invoice_type IN ('PURCHASE','SUPPLIER')
                  AND i.notes LIKE 'Công nợ nhập hàng / tồn kho NCC (%'
                  AND NOT EXISTS (
                      SELECT 1 FROM payment_allocations pa
                      WHERE pa.invoice_id = i.id AND pa.deleted_at IS NULL
                  )";

            if (devId > 0)
            {
                Exec(c, t, $"DELETE FROM invoice_lines WHERE invoice_id IN ({oldUnpaidPurchaseSql})");
                Exec(c, t, $"DELETE FROM invoices WHERE id IN ({oldUnpaidPurchaseSql})");
            }
            else
            {
                Exec(c, t, $"UPDATE invoice_lines SET deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE deleted_at IS NULL AND invoice_id IN ({oldUnpaidPurchaseSql})");
                Exec(c, t, $"UPDATE invoices SET status='VOID', deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE deleted_at IS NULL AND id IN ({oldUnpaidPurchaseSql})");
            }

            // 3. Tổng hợp chính xác Tồn kho thực tế hiện tại (khớp 100% bảng Tồn kho, loại trừ Thiết bị hoàn trả HOANTRA)
            var bySupplier = new Dictionary<long, List<(long ProdId, string Sku, string Name, bool IsImei, long Qty, long UnitCost)>>();

            long LookupUnitCost(long supId, long prodId) => N(c, t, @"
                SELECT COALESCE(
                    NULLIF((SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp
                            JOIN suppliers s ON s.group_id = gp.supplier_group_id
                            WHERE s.id = $sup AND gp.product_id = $prod AND gp.deleted_at IS NULL
                            ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1), 0),
                    NULLIF((SELECT gp2.unit_cost_vnd FROM v7_supplier_group_prices gp2
                            WHERE gp2.product_id = $prod AND gp2.deleted_at IS NULL
                            ORDER BY gp2.effective_from DESC, gp2.id DESC LIMIT 1), 0),
                    (SELECT base_cost_vnd FROM products WHERE id = $prod),
                    0)", ("$sup", supId), ("$prod", prodId));

            // 3A. Thiết bị có IMEI đang Tồn kho (status = 'IN_STOCK')
            var imeiStock = QueryAny(c, t, @"
                SELECT COALESCE(
                           u.supplier_id,
                           (SELECT s2.id FROM suppliers s2 LEFT JOIN supplier_groups sg2 ON sg2.id = s2.group_id
                            JOIN v7_supplier_group_prices gp2 ON gp2.supplier_group_id = s2.group_id
                            WHERE gp2.product_id = p.id AND s2.deleted_at IS NULL AND gp2.deleted_at IS NULL
                              AND UPPER(COALESCE(sg2.code,'')) <> 'HOANTRA'
                              AND LOWER(COALESCE(s2.name,'')) NOT LIKE '%hoàn trả%'
                              AND LOWER(COALESCE(sg2.name,'')) NOT LIKE '%hoàn trả%'
                            ORDER BY gp2.effective_from DESC, s2.id LIMIT 1),
                           0
                       ) AS resolved_sup_id,
                       p.id, p.sku, p.name, COUNT(*) AS stock_qty
                FROM stock_units u
                JOIN products p ON p.id = u.product_id
                LEFT JOIN suppliers s ON s.id = u.supplier_id
                LEFT JOIN supplier_groups sg ON sg.id = s.group_id
                WHERE u.deleted_at IS NULL AND p.deleted_at IS NULL
                  AND u.status = 'IN_STOCK'
                  AND UPPER(COALESCE(sg.code,'')) <> 'HOANTRA'
                  AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%'
                  AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%'
                GROUP BY resolved_sup_id, p.id
                HAVING COUNT(*) > 0
                ORDER BY p.sku",
                r => (SupId: L(r, 0), ProdId: L(r, 1), Sku: S(r, 2), Name: S(r, 3), Qty: L(r, 4)));

            foreach (var row in imeiStock)
            {
                if (row.SupId <= 0) continue;
                var cost = LookupUnitCost(row.SupId, row.ProdId);
                if (cost <= 0) continue;
                if (!bySupplier.TryGetValue(row.SupId, out var list))
                {
                    list = [];
                    bySupplier[row.SupId] = list;
                }
                list.Add((row.ProdId, row.Sku, row.Name, true, row.Qty, cost));
            }

            // 3B. Hàng hóa không IMEI đang Tồn kho (tổng delta_qty > 0 tại các kho & vị trí hoạt động)
            var qtyStock = QueryAny(c, t, @"
                SELECT COALESCE(
                           (SELECT s2.id FROM suppliers s2 LEFT JOIN supplier_groups sg2 ON sg2.id = s2.group_id
                            JOIN v7_supplier_group_prices gp2 ON gp2.supplier_group_id = s2.group_id
                            WHERE gp2.product_id = p.id AND s2.deleted_at IS NULL AND gp2.deleted_at IS NULL
                              AND UPPER(COALESCE(sg2.code,'')) <> 'HOANTRA'
                              AND LOWER(COALESCE(s2.name,'')) NOT LIKE '%hoàn trả%'
                              AND LOWER(COALESCE(sg2.name,'')) NOT LIKE '%hoàn trả%'
                            ORDER BY gp2.effective_from DESC, s2.id LIMIT 1),
                           0
                       ) AS resolved_sup_id,
                       p.id, p.sku, p.name, COALESCE(SUM(q.delta_qty), 0) AS stock_qty
                FROM quantity_movements q
                JOIN products p ON p.id = q.product_id
                JOIN warehouses w ON w.id = q.warehouse_id
                JOIN warehouse_locations l ON l.id = q.location_id
                WHERE q.deleted_at IS NULL AND p.deleted_at IS NULL AND w.deleted_at IS NULL AND p.is_serialized = 0
                GROUP BY p.id
                HAVING COALESCE(SUM(q.delta_qty), 0) > 0
                ORDER BY p.sku",
                r => (SupId: L(r, 0), ProdId: L(r, 1), Sku: S(r, 2), Name: S(r, 3), Qty: L(r, 4)));

            foreach (var row in qtyStock)
            {
                if (row.SupId <= 0) continue;
                var cost = LookupUnitCost(row.SupId, row.ProdId);
                if (cost <= 0) continue;
                if (!bySupplier.TryGetValue(row.SupId, out var list))
                {
                    list = [];
                    bySupplier[row.SupId] = list;
                }
                list.Add((row.ProdId, row.Sku, row.Name, false, row.Qty, cost));
            }

            // 4. Tạo chứng từ Công nợ Nhà cung cấp chuẩn theo đúng Tồn kho cho từng Nhà cung cấp
            foreach (var (supId, items) in bySupplier.OrderBy(x => x.Key))
            {
                var ordered = items.OrderBy(x => x.Sku, StringComparer.OrdinalIgnoreCase).ToList();
                var totalAmt = ordered.Sum(x => x.Qty * x.UnitCost);
                var totalQty = ordered.Sum(x => x.Qty);
                if (totalAmt <= 0 || totalQty <= 0) continue;

                var supInfo = QueryAny(c, t, "SELECT code, name FROM suppliers WHERE id=$id", r => (Code: S(r, 0), Name: S(r, 1)), ("$id", supId)).FirstOrDefault();
                var supCode = string.IsNullOrWhiteSpace(supInfo.Code) ? $"NCC{supId:D5}" : supInfo.Code;
                var invNo = $"NK-{supCode}-TONKHO";
                var isSettledOldStock = true;
                var note = $"Tồn kho cũ đầu kỳ — Đã tất toán & chốt số đưa về 0 ({supCode} — {supInfo.Name} · {totalQty:N0} SP)";

                Exec(c, t, @"INSERT INTO invoices(invoice_no,invoice_type,supplier_id,issued_at,due_at,amount_vnd,status,is_locked,locked_at,notes)
                    VALUES($no,'PURCHASE',$sup,datetime('now','+7 hours'),date('now','+7 hours','+30 days'),$amt,$st,$lk,CASE WHEN $lk=1 THEN datetime('now','+7 hours') ELSE NULL END,$note)",
                    ("$no", invNo), ("$sup", supId), ("$amt", totalAmt),
                    ("$st", isSettledOldStock ? "PAID" : "OPEN"),
                    ("$lk", isSettledOldStock ? 1 : 0),
                    ("$note", note));
                var invId = N(c, t, "SELECT last_insert_rowid()");

                foreach (var it in ordered)
                {
                    var kindLabel = it.IsImei ? "Tồn kho IMEI" : "Tồn kho hàng hóa";
                    Exec(c, t, @"INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd)
                        VALUES($i,$d,$p,$q,$c)",
                        ("$i", invId),
                        ("$d", $"{kindLabel}: {it.Sku} — {it.Name}"),
                        ("$p", it.ProdId),
                        ("$q", it.Qty),
                        ("$c", it.UnitCost));
                }
            }
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public DashboardVm Dashboard()
    {
        using var c = Open();
        long K(string sql) => N(c, null, sql);
        return new DashboardVm(
          K("SELECT COUNT(*) FROM products WHERE is_active=1 AND deleted_at IS NULL"),
          K("SELECT COUNT(*) FROM customers WHERE deleted_at IS NULL"),
          K("SELECT COUNT(*) FROM stock_units WHERE status='IN_STOCK' AND deleted_at IS NULL"),
          K("SELECT COUNT(*) FROM stock_units WHERE status='CONSIGNED' AND deleted_at IS NULL"),
          K("SELECT COUNT(*) FROM activations WHERE status='ACTIVE' AND COALESCE(is_pre_declared,0)=0 AND COALESCE(is_renewal_cancelled,0)=0 AND deleted_at IS NULL AND date(expires_at)>=date('now')"),
          K("SELECT COUNT(*) FROM activations WHERE status='ACTIVE' AND COALESCE(is_pre_declared,0)=0 AND COALESCE(is_renewal_cancelled,0)=0 AND deleted_at IS NULL AND date(expires_at) BETWEEN date('now') AND date('now','+30 days')"),
          K("SELECT COUNT(*) FROM v7_orders WHERE status IN ('PENDING','APPROVED','DISPATCHED','REPORTED') AND deleted_at IS NULL"),
          K("SELECT COALESCE(SUM(CASE WHEN i.status='PAID' THEN 0 ELSE i.amount_vnd-COALESCE(i.offset_vnd,0)-COALESCE(p.paid,0) END),0) FROM invoices i LEFT JOIN (SELECT invoice_id,SUM(allocated_vnd) paid FROM payment_allocations WHERE deleted_at IS NULL GROUP BY invoice_id) p ON p.invoice_id=i.id WHERE i.deleted_at IS NULL AND i.status!='VOID' AND i.invoice_type IN ('SALE','RENEWAL')"),
          K("SELECT COALESCE(SUM(amount_vnd),0) FROM invoices WHERE deleted_at IS NULL AND invoice_type IN ('SALE','RENEWAL') AND status!='VOID'"),
          K("SELECT COALESCE(SUM(pa.allocated_vnd),0) FROM payment_allocations pa JOIN payments p ON p.id=pa.payment_id WHERE p.deleted_at IS NULL AND pa.deleted_at IS NULL AND p.direction='IN'"),
          K("SELECT COALESCE(SUM(amount_vnd),0) FROM invoices WHERE deleted_at IS NULL AND invoice_type='RENEWAL' AND status!='VOID'")
        );
    }

    public ExecutiveDashboardVm ExecutiveDashboard(int? year = null, int? month = null)
    {
        using var c = Open();
        var today = DateTime.Today;

        static bool TryParseYm(string? raw, out int y, out int m)
        {
            y = 0;
            m = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var s = raw.Trim();
            if (s.Length >= 7 && s[4] == '-'
                && int.TryParse(s[..4], out y)
                && int.TryParse(s.Substring(5, 2), out m)
                && y is >= 2000 and <= 2100
                && m is >= 1 and <= 12)
            {
                return true;
            }
            if (DateTime.TryParse(s, out var dt))
            {
                y = dt.Year;
                m = dt.Month;
                return true;
            }
            return false;
        }

        // 1. Nạp danh sách chứng từ Hóa đơn (SALE, RENEWAL, PURCHASE, SUPPLIER, SERVICE, COMMISSION) kèm Đã thu/chi & Giá vốn hàng bán (Giá nhập)
        var invRows = Query(c, @"
            SELECT i.id,
                   i.invoice_no,
                   i.invoice_type,
                   COALESCE(NULLIF(i.issued_at,''), i.created_at) AS eff_date,
                   i.amount_vnd,
                   CASE WHEN i.status='PAID' THEN i.amount_vnd
                        ELSE MIN(i.amount_vnd, COALESCE(i.offset_vnd,0) + COALESCE(pa.paid_vnd,0))
                   END AS settled_vnd,
                   CASE
                     WHEN i.invoice_type = 'SALE' THEN
                       CASE
                         WHEN i.v7_order_id IS NOT NULL THEN
                           COALESCE(
                             NULLIF((SELECT SUM(l.unit_cost_snapshot_vnd * CASE WHEN l.quantity > 0 THEN l.quantity ELSE 1 END)
                                     FROM v7_order_lines l WHERE l.order_id = i.v7_order_id AND l.deleted_at IS NULL), 0),
                             (SELECT COALESCE(o.unit_cost_snapshot_vnd, 0) FROM v7_orders o WHERE o.id = i.v7_order_id AND o.deleted_at IS NULL),
                             0
                           )
                         ELSE
                           COALESCE(
                             (SELECT SUM(il.quantity * COALESCE(
                                       NULLIF(p.base_cost_vnd, 0),
                                       (SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp
                                        WHERE gp.product_id = p.id AND gp.deleted_at IS NULL AND gp.unit_cost_vnd > 0
                                        ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1),
                                       0))
                              FROM invoice_lines il
                              LEFT JOIN products p ON p.id = il.product_id
                              WHERE il.invoice_id = i.id AND il.deleted_at IS NULL),
                             0
                           )
                       END
                     WHEN i.invoice_type = 'RENEWAL' THEN
                       CASE
                         WHEN i.v7_order_id IS NOT NULL THEN
                           COALESCE(
                             NULLIF((SELECT SUM(pi.amount_vnd) FROM invoices pi
                                     WHERE pi.v7_order_id = i.v7_order_id
                                       AND pi.invoice_type IN ('PURCHASE','SUPPLIER')
                                       AND pi.deleted_at IS NULL AND pi.status != 'VOID'), 0),
                             NULLIF((SELECT SUM(COALESCE(r.renewal_cost_vnd, 0)) FROM renewals r
                                     WHERE r.v7_order_id = i.v7_order_id AND r.deleted_at IS NULL), 0),
                             (SELECT COALESCE(SUM(l.unit_cost_snapshot_vnd * CASE WHEN l.quantity > 0 THEN l.quantity ELSE 1 END), 0)
                              FROM v7_order_lines l WHERE l.order_id = i.v7_order_id AND l.deleted_at IS NULL),
                             0
                           )
                         WHEN i.renewal_id IS NOT NULL THEN
                           COALESCE((SELECT r.renewal_cost_vnd FROM renewals r WHERE r.id = i.renewal_id AND r.deleted_at IS NULL), 0)
                         ELSE 0
                       END
                     ELSE 0
                   END AS cogs_vnd
            FROM invoices i
            LEFT JOIN (
                SELECT invoice_id, SUM(allocated_vnd) AS paid_vnd
                FROM payment_allocations
                WHERE deleted_at IS NULL
                GROUP BY invoice_id
            ) pa ON pa.invoice_id = i.id
            WHERE i.deleted_at IS NULL AND i.status != 'VOID'",
            r =>
            {
                var dtStr = S(r, 3);
                var ok = TryParseYm(dtStr, out var y, out var m);
                return (
                    Id: L(r, 0),
                    No: S(r, 1),
                    Type: S(r, 2),
                    Year: ok ? y : today.Year,
                    Month: ok ? m : today.Month,
                    Amount: L(r, 4),
                    Settled: Math.Max(0, L(r, 5)),
                    Cogs: Math.Max(0, L(r, 6))
                );
            });

        // 2. Nạp các phiếu chi vận hành trực tiếp (không phân bổ vào hóa đơn NCC, loại trừ CHI_NCC & CHI_GIA_HAN_DINH_VI vì đã nằm trong Giá vốn hàng bán)
        var directOutRows = Query(c, @"
            SELECT COALESCE(ec.code, 'CHI_KHAC') AS cat_code,
                   COALESCE(ec.name, 'Chi phí vận hành khác') AS cat_name,
                   COALESCE(NULLIF(p.paid_at,''), p.created_at) AS eff_date,
                   p.amount_vnd
            FROM payments p
            LEFT JOIN expense_categories ec ON ec.id = p.expense_category_id
            WHERE p.deleted_at IS NULL
              AND p.direction = 'OUT'
              AND NOT EXISTS (SELECT 1 FROM payment_allocations pa WHERE pa.payment_id = p.id AND pa.deleted_at IS NULL)
              AND NOT EXISTS (SELECT 1 FROM v7_sales_returns sr WHERE sr.deleted_at IS NULL AND sr.refund_payment_id = p.id)
              AND COALESCE(ec.code, '') NOT IN ('CHI_NCC', 'CHI_GIA_HAN_DINH_VI')",
            r =>
            {
                var ok = TryParseYm(S(r, 2), out var y, out var m);
                return (
                    Code: S(r, 0),
                    Name: S(r, 1),
                    Year: ok ? y : today.Year,
                    Month: ok ? m : today.Month,
                    Amount: Math.Max(0, L(r, 3))
                );
            });

        var writeOffDashRows = Query(c, @"
            SELECT occurred_at, total_cost_vnd
            FROM stock_writeoffs
            WHERE deleted_at IS NULL AND total_cost_vnd > 0",
            r =>
            {
                var ok = TryParseYm(S(r, 0), out var y, out var m);
                return (
                    Code: "CHI_XUAT_HUY_HANG",
                    Name: "Xuất hủy hàng hóa",
                    Year: ok ? y : today.Year,
                    Month: ok ? m : today.Month,
                    Amount: Math.Max(0, L(r, 1))
                );
            });
        directOutRows.AddRange(writeOffDashRows);

        var salesRetDashRows = Query(c, @"
            SELECT returned_at, return_amount_vnd, return_cogs_vnd
            FROM v7_sales_returns
            WHERE deleted_at IS NULL",
            r =>
            {
                var ok = TryParseYm(S(r, 0), out var y, out var m);
                return (
                    Year: ok ? y : today.Year,
                    Month: ok ? m : today.Month,
                    ReturnAmt: Math.Max(0, L(r, 1)),
                    ReturnCogs: Math.Max(0, L(r, 2))
                );
            });

        var yearSet = new HashSet<int> { today.Year };
        foreach (var row in invRows) yearSet.Add(row.Year);
        foreach (var row in directOutRows) yearSet.Add(row.Year);
        if (year.HasValue) yearSet.Add(year.Value);
        var availableYears = yearSet.OrderByDescending(y => y).ToList();

        var effMonth = (year.HasValue && month is >= 1 and <= 12) ? month : null;
        var chartYear = year ?? today.Year;
        var periodLabel = !year.HasValue
            ? "Toàn thời gian (Lũy kế)"
            : effMonth.HasValue
                ? $"Tháng {effMonth.Value:00}/{year.Value}"
                : $"Cả năm {year.Value} (12 tháng)";

        bool InPeriod(int y, int m) =>
            (!year.HasValue || y == year.Value) && (!effMonth.HasValue || m == effMonth.Value);

        // Helper tính chi phí vận hành cho 1 tập hóa đơn & phiếu chi (chống cộng trùng Công lắp SERVICE invoice với phiếu chi lẻ CHI_CONG_LAP, và COMMISSION invoice với CHI_HOA_HONG)
        static (long TotalOpEx, List<(string Code, string Name, long Amount)> Items) CalcOperatingExpenses(
            IEnumerable<(long Id, string No, string Type, int Year, int Month, long Amount, long Settled, long Cogs)> invSubset,
            IEnumerable<(string Code, string Name, int Year, int Month, long Amount)> outSubset)
        {
            var invList = invSubset as IReadOnlyList<(long Id, string No, string Type, int Year, int Month, long Amount, long Settled, long Cogs)> ?? invSubset.ToList();
            var outList = outSubset as IReadOnlyList<(string Code, string Name, int Year, int Month, long Amount)> ?? outSubset.ToList();

            // Tính theo từng tháng để chống trùng Công lắp / Hoa hồng trong từng kỳ
            var ymKeys = invList.Select(x => (x.Year, x.Month))
                .Concat(outList.Select(x => (x.Year, x.Month)))
                .Distinct()
                .ToList();

            long totalTechFee = 0;
            long totalCommFee = 0;
            foreach (var (yy, mm) in ymKeys)
            {
                var srvInv = invList.Where(x => x.Year == yy && x.Month == mm && x.Type == "SERVICE").Sum(x => x.Amount);
                var srvCash = outList.Where(x => x.Year == yy && x.Month == mm && x.Code == "CHI_CONG_LAP").Sum(x => x.Amount);
                totalTechFee += Math.Max(srvInv, srvCash);

                var comInv = invList.Where(x => x.Year == yy && x.Month == mm && x.Type == "COMMISSION").Sum(x => x.Amount);
                var comCash = outList.Where(x => x.Year == yy && x.Month == mm && x.Code == "CHI_HOA_HONG").Sum(x => x.Amount);
                totalCommFee += Math.Max(comInv, comCash);
            }

            var bucket = new Dictionary<string, (string Name, long Amount)>(StringComparer.OrdinalIgnoreCase);
            if (totalTechFee > 0)
                bucket["CONG_KY_THUAT"] = ("Công kỹ thuật lắp đặt", totalTechFee);
            if (totalCommFee > 0)
                bucket["HOA_HONG_NVBH"] = ("Hoa hồng Nhân viên bán hàng", totalCommFee);

            foreach (var o in outList)
            {
                if (o.Code is "CHI_CONG_LAP" or "CHI_HOA_HONG" || o.Amount <= 0)
                    continue;
                if (bucket.TryGetValue(o.Code, out var cur))
                    bucket[o.Code] = (cur.Name, cur.Amount + o.Amount);
                else
                    bucket[o.Code] = (o.Name, o.Amount);
            }

            var items = bucket
                .Select(kv => (Code: kv.Key, kv.Value.Name, kv.Value.Amount))
                .OrderByDescending(x => x.Amount)
                .ToList();
            return (items.Sum(x => x.Amount), items);
        }

        DashboardPeriodPointVm BuildPoint(string key, string label, int y, int? m,
            IEnumerable<(long Id, string No, string Type, int Year, int Month, long Amount, long Settled, long Cogs)> invSub,
            IEnumerable<(string Code, string Name, int Year, int Month, long Amount)> outSub,
            IEnumerable<(int Year, int Month, long ReturnAmt, long ReturnCogs)> retSub)
        {
            var invs = invSub.ToList();
            var outs = outSub.ToList();
            var rets = retSub.ToList();
            var custInvs = invs.Where(x => x.Type is "SALE" or "RENEWAL").ToList();
            var supInvs = invs.Where(x => x.Type is "PURCHASE" or "SUPPLIER").ToList();
            var saleRev = Math.Max(0, custInvs.Where(x => x.Type == "SALE").Sum(x => x.Amount) - rets.Sum(x => x.ReturnAmt));
            var renRev = custInvs.Where(x => x.Type == "RENEWAL").Sum(x => x.Amount);
            var totRev = saleRev + renRev;
            var rec = custInvs.Sum(x => x.Settled);
            var cogs = Math.Max(0, custInvs.Sum(x => x.Cogs) - rets.Sum(x => x.ReturnCogs));
            var (opEx, _) = CalcOperatingExpenses(invs, outs);
            return new DashboardPeriodPointVm(
                key, label, y, m,
                custInvs.Count,
                saleRev, renRev, totRev, rec,
                cogs, opEx, totRev - cogs - opEx,
                supInvs.Count,
                supInvs.Sum(x => x.Amount));
        }

        var monthlySeries = Enumerable.Range(1, 12)
            .Select(m => BuildPoint(
                $"{chartYear:0000}-{m:00}",
                $"T{m:00}",
                chartYear,
                m,
                invRows.Where(x => x.Year == chartYear && x.Month == m),
                directOutRows.Where(x => x.Year == chartYear && x.Month == m),
                salesRetDashRows.Where(x => x.Year == chartYear && x.Month == m)))
            .ToList();

        var yearlySeries = availableYears
            .OrderBy(y => y)
            .Select(y => BuildPoint(
                $"{y:0000}",
                $"Năm {y}",
                y,
                null,
                invRows.Where(x => x.Year == y),
                directOutRows.Where(x => x.Year == y),
                salesRetDashRows.Where(x => x.Year == y)))
            .ToList();

        // 3. Tổng hợp số liệu tài chính & KH/NCC cho Kỳ đang chọn
        var periodInvs = invRows.Where(x => InPeriod(x.Year, x.Month)).ToList();
        var periodOuts = directOutRows.Where(x => InPeriod(x.Year, x.Month)).ToList();
        var periodRets = salesRetDashRows.Where(x => InPeriod(x.Year, x.Month)).ToList();

        var periodCustInvs = periodInvs.Where(x => x.Type is "SALE" or "RENEWAL").ToList();
        var periodSaleInvs = periodCustInvs.Where(x => x.Type == "SALE").ToList();
        var periodRenInvs = periodCustInvs.Where(x => x.Type == "RENEWAL").ToList();
        var periodSupInvs = periodInvs.Where(x => x.Type is "PURCHASE" or "SUPPLIER").ToList();

        var saleRevPeriod = Math.Max(0, periodSaleInvs.Sum(x => x.Amount) - periodRets.Sum(x => x.ReturnAmt));
        var renRevPeriod = periodRenInvs.Sum(x => x.Amount);
        var totalRevPeriod = saleRevPeriod + renRevPeriod;

        var saleCogsPeriod = Math.Max(0, periodSaleInvs.Sum(x => x.Cogs) - periodRets.Sum(x => x.ReturnCogs));
        var renCogsPeriod = periodRenInvs.Sum(x => x.Cogs);
        var totalCogsPeriod = saleCogsPeriod + renCogsPeriod;

        var (opExPeriod, opExRawItems) = CalcOperatingExpenses(periodInvs, periodOuts);
        var totalCostsPeriod = totalCogsPeriod + opExPeriod;
        var netProfitPeriod = totalRevPeriod - totalCostsPeriod;

        var opExSlices = opExRawItems
            .Select(x => new DashboardCostSliceVm(
                x.Code,
                x.Name,
                x.Amount,
                totalRevPeriod > 0 ? Math.Round(100.0 * x.Amount / totalRevPeriod, 1) : 0))
            .ToList();

        var custPaidPeriod = periodCustInvs.Sum(x => x.Settled);
        var custBalPeriod = Math.Max(0, totalRevPeriod - custPaidPeriod);

        var supTotalPeriod = periodSupInvs.Sum(x => x.Amount);
        var supPaidPeriod = periodSupInvs.Sum(x => x.Settled);
        var supBalPeriod = Math.Max(0, supTotalPeriod - supPaidPeriod);
        var supRenOrPartnerCnt = periodSupInvs.Count(x =>
            x.No.StartsWith("GNCC-", StringComparison.OrdinalIgnoreCase) ||
            x.No.StartsWith("LNCC-", StringComparison.OrdinalIgnoreCase));
        var supPurchaseCnt = periodSupInvs.Count - supRenOrPartnerCnt;

        // 4. Tổng tỉ lệ Thiết bị & Gia hạn / Lý do hủy gia hạn
        var devRows = Query(c, @"
            SELECT a.id,
                   a.customer_id,
                   a.expires_at,
                   a.status,
                   COALESCE(a.is_pre_declared, 0),
                   COALESCE(a.is_renewal_cancelled, 0),
                   COALESCE(a.cancel_reason_id, 0),
                   COALESCE(a.cancel_reason, ''),
                   COALESCE(a.renewal_count, 0)
            FROM activations a
            WHERE a.deleted_at IS NULL",
            r => (
                Id: L(r, 0),
                CustomerId: L(r, 1),
                ExpiresAt: S(r, 2),
                Status: S(r, 3),
                IsPre: L(r, 4) != 0,
                IsCancelled: L(r, 5) != 0,
                ReasonId: L(r, 6),
                ReasonText: S(r, 7),
                RenewalCount: L(r, 8)
            ));

        long preDeclaredCnt = 0, lockedCnt = 0, cancelledCnt = 0, activeOver30Cnt = 0, due30Cnt = 0, due10Cnt = 0, expiredCnt = 0, everRenewedCnt = 0;
        foreach (var d in devRows)
        {
            if (d.IsPre)
            {
                preDeclaredCnt++;
                continue;
            }
            if (d.RenewalCount > 0)
                everRenewedCnt++;

            if (d.IsCancelled)
            {
                cancelledCnt++;
                continue;
            }
            if (string.Equals(d.Status, "DISABLED", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.Status, "LOCKED", StringComparison.OrdinalIgnoreCase))
            {
                lockedCnt++;
                continue;
            }

            var days = ExcelExporter.TryParseDeviceDate(d.ExpiresAt, out var expDt)
                ? (expDt.Date - today).Days
                : 0;
            if (days < 0)
            {
                expiredCnt++;
            }
            else
            {
                if (days <= 10) due10Cnt++;
                if (days <= 30) due30Cnt++;
                else activeOver30Cnt++;
            }
        }
        var totalManagedDevs = devRows.Count - preDeclaredCnt;

        // 5. Tỉ lệ gia hạn theo Khách hàng (%)
        var allRenewalRows = Query(c, @"
            SELECT COALESCE(r.customer_id, a.customer_id) AS cust_id,
                   COALESCE(NULLIF(cu.name,''), NULLIF(a.agency_name,''), 'Khách lẻ') AS cust_name,
                   r.activation_id,
                   r.amount_vnd,
                   COALESCE(NULLIF(r.renewed_at,''), r.created_at) AS eff_date
            FROM renewals r
            JOIN activations a ON a.id = r.activation_id
            LEFT JOIN customers cu ON cu.id = COALESCE(r.customer_id, a.customer_id)
            WHERE r.deleted_at IS NULL AND a.deleted_at IS NULL",
            r =>
            {
                var ok = TryParseYm(S(r, 4), out var y, out var m);
                return (
                    CustomerId: L(r, 0),
                    CustomerName: S(r, 1),
                    ActivationId: L(r, 2),
                    Amount: Math.Max(0, L(r, 3)),
                    Year: ok ? y : today.Year,
                    Month: ok ? m : today.Month
                );
            });

        var periodRenewalRows = allRenewalRows.Where(x => InPeriod(x.Year, x.Month)).ToList();
        var periodRenTurns = periodRenewalRows.Count;
        var periodRenAmt = periodRenewalRows.Sum(x => x.Amount);

        var usingAllTimeFallback = periodRenewalRows.Count == 0 && allRenewalRows.Count > 0;
        var sourceRenewalForShare = usingAllTimeFallback ? allRenewalRows : periodRenewalRows;
        var totalShareTurns = Math.Max(1, sourceRenewalForShare.Count);
        var totalShareAmt = Math.Max(1L, sourceRenewalForShare.Sum(x => x.Amount));

        var groupedCustRen = sourceRenewalForShare
            .GroupBy(x => (x.CustomerId, Name: x.CustomerName.Trim()))
            .Select(g => (
                g.Key.CustomerId,
                g.Key.Name,
                Turns: (long)g.Count(),
                Devs: (long)g.Select(z => z.ActivationId).Distinct().Count(),
                Amt: g.Sum(z => z.Amount)
            ))
            .OrderByDescending(x => x.Turns)
            .ThenByDescending(x => x.Amt)
            .ToList();

        var custShares = new List<DashboardCustomerRenewalShareVm>();
        foreach (var item in groupedCustRen.Take(6))
        {
            custShares.Add(new DashboardCustomerRenewalShareVm(
                item.CustomerId,
                item.Name,
                item.Turns,
                item.Devs,
                item.Amt,
                Math.Round(100.0 * item.Turns / totalShareTurns, 1),
                Math.Round(100.0 * item.Amt / totalShareAmt, 1)));
        }
        if (groupedCustRen.Count > 6)
        {
            var rest = groupedCustRen.Skip(6).ToList();
            var restTurns = rest.Sum(x => x.Turns);
            var restDevs = rest.Sum(x => x.Devs);
            var restAmt = rest.Sum(x => x.Amt);
            custShares.Add(new DashboardCustomerRenewalShareVm(
                0,
                $"Khách hàng khác ({rest.Count} đơn vị)",
                restTurns,
                restDevs,
                restAmt,
                Math.Round(100.0 * restTurns / totalShareTurns, 1),
                Math.Round(100.0 * restAmt / totalShareAmt, 1)));
        }

        // 6. Tỉ lệ từng Lý do hủy gia hạn (%)
        var definedReasons = RenewalCancelReasons(includeInactive: false);
        var reasonMap = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var dr in definedReasons)
            reasonMap[dr.Name] = 0;

        foreach (var cd in devRows.Where(x => !x.IsPre && x.IsCancelled))
        {
            var baseReason = string.IsNullOrWhiteSpace(cd.ReasonText)
                ? "Chưa phân loại lý do"
                : (cd.ReasonText.Contains(" — ", StringComparison.Ordinal)
                    ? cd.ReasonText.Split(" — ", 2)[0].Trim()
                    : cd.ReasonText.Trim());
            reasonMap[baseReason] = reasonMap.TryGetValue(baseReason, out var curCnt) ? curCnt + 1 : 1;
        }

        var dueAndOutcomePool = Math.Max(1L, everRenewedCnt + expiredCnt + cancelledCnt);
        var cancelDenom = Math.Max(1L, cancelledCnt);
        var cancelReasonShares = reasonMap
            .Select(kv => new DashboardReasonShareVm(
                kv.Key,
                kv.Value,
                cancelledCnt > 0 ? Math.Round(100.0 * kv.Value / cancelDenom, 1) : 0,
                Math.Round(100.0 * kv.Value / dueAndOutcomePool, 1)))
            .OrderByDescending(x => x.DeviceCount)
            .ThenBy(x => x.ReasonName)
            .ToList();

        return new ExecutiveDashboardVm(
            AvailableYears: availableYears,
            SelectedYear: year,
            SelectedMonth: effMonth,
            PeriodLabel: periodLabel,
            ChartYear: chartYear,
            MonthlySeries: monthlySeries,
            YearlySeries: yearlySeries,
            SaleRevenueVnd: saleRevPeriod,
            RenewalRevenueVnd: renRevPeriod,
            TotalRevenueVnd: totalRevPeriod,
            SaleCogsVnd: saleCogsPeriod,
            RenewalCogsVnd: renCogsPeriod,
            TotalCogsVnd: totalCogsPeriod,
            OperatingExpenseVnd: opExPeriod,
            TotalCostsVnd: totalCostsPeriod,
            NetProfitVnd: netProfitPeriod,
            OperatingExpenseItems: opExSlices,
            CustomerOrderCount: periodCustInvs.Count,
            CustomerSaleOrderCount: periodSaleInvs.Count,
            CustomerRenewalOrderCount: periodRenInvs.Count,
            CustomerTotalVnd: totalRevPeriod,
            CustomerPaidVnd: custPaidPeriod,
            CustomerBalanceVnd: custBalPeriod,
            SupplierOrderCount: periodSupInvs.Count,
            SupplierPurchaseOrderCount: supPurchaseCnt,
            SupplierRenewalOrPartnerCount: supRenOrPartnerCnt,
            SupplierTotalVnd: supTotalPeriod,
            SupplierPaidVnd: supPaidPeriod,
            SupplierBalanceVnd: supBalPeriod,
            TotalManagedDevices: totalManagedDevs,
            ActiveOver30Devices: activeOver30Cnt,
            Due30Devices: due30Cnt,
            Due10Devices: due10Cnt,
            ExpiredDevices: expiredCnt,
            CancelledRenewalDevices: cancelledCnt,
            LockedDevices: lockedCnt,
            PreDeclaredDevices: preDeclaredCnt,
            EverRenewedDevices: everRenewedCnt,
            PeriodRenewalTurns: periodRenTurns,
            PeriodRenewalAmountVnd: periodRenAmt,
            CustomerSharesUsingAllTimeFallback: usingAllTimeFallback,
            CustomerRenewalShares: custShares,
            CancelReasonShares: cancelReasonShares);
    }

    public FinancialIncomeStatementVm FinancialIncomeStatement(
        int year,
        int? month = null,
        string scopeMode = "ACTIVE_MONTHS",
        string? branchName = null)
    {
        using var c = Open();
        var today = DateTime.Today;
        var effYear = year is >= 2000 and <= 2100 ? year : today.Year;
        var effMonth = month is >= 1 and <= 12 ? month : null;
        var normScope = string.IsNullOrWhiteSpace(scopeMode) ? "ACTIVE_MONTHS" : scopeMode.Trim().ToUpperInvariant();
        var effBranch = string.IsNullOrWhiteSpace(branchName) ? "Chi nhánh Hồ Chí Minh" : branchName.Trim();

        static bool TryParseYmAndDisplay(string? raw, out int y, out int m, out string displayDt)
        {
            y = 0;
            m = 0;
            displayDt = "";
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var s = raw.Trim();
            displayDt = VnDateTimeHelper.FormatDisplay(s, false);
            if (s.Length >= 7 && s[4] == '-'
                && int.TryParse(s[..4], out y)
                && int.TryParse(s.Substring(5, 2), out m)
                && y is >= 2000 and <= 2100
                && m is >= 1 and <= 12)
            {
                return true;
            }
            if (DateTime.TryParse(s, out var dt))
            {
                y = dt.Year;
                m = dt.Month;
                if (string.IsNullOrWhiteSpace(displayDt))
                    displayDt = dt.ToString("dd/MM/yyyy");
                return true;
            }
            return false;
        }

        // 1. Nạp chứng từ hóa đơn (SALE, RENEWAL, SERVICE, COMMISSION) + Giá vốn hàng bán (COGS) + Chiết khấu cấn trừ trực tiếp
        var invRows = Query(c, @"
            SELECT i.id,
                   i.invoice_no,
                   i.invoice_type,
                   COALESCE(NULLIF(i.issued_at,''), i.created_at) AS eff_date,
                   i.amount_vnd,
                   COALESCE(i.offset_vnd, 0) AS offset_vnd,
                   COALESCE(i.notes, '') AS notes,
                   COALESCE(NULLIF(cu.name,''), NULLIF(sp.name,''), 'Khách hàng / Đối tác') AS partner_name,
                   CASE
                     WHEN i.invoice_type = 'SALE' THEN
                       CASE
                         WHEN i.v7_order_id IS NOT NULL THEN
                           COALESCE(
                             NULLIF((SELECT SUM(l.unit_cost_snapshot_vnd * CASE WHEN l.quantity > 0 THEN l.quantity ELSE 1 END)
                                     FROM v7_order_lines l WHERE l.order_id = i.v7_order_id AND l.deleted_at IS NULL), 0),
                             (SELECT COALESCE(o.unit_cost_snapshot_vnd, 0) FROM v7_orders o WHERE o.id = i.v7_order_id AND o.deleted_at IS NULL),
                             0
                           )
                         ELSE
                           COALESCE(
                             (SELECT SUM(il.quantity * COALESCE(
                                       NULLIF(p.base_cost_vnd, 0),
                                       (SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp
                                        WHERE gp.product_id = p.id AND gp.deleted_at IS NULL AND gp.unit_cost_vnd > 0
                                        ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1),
                                       0))
                              FROM invoice_lines il
                              LEFT JOIN products p ON p.id = il.product_id
                              WHERE il.invoice_id = i.id AND il.deleted_at IS NULL),
                             0
                           )
                       END
                     WHEN i.invoice_type = 'RENEWAL' THEN
                       CASE
                         WHEN i.v7_order_id IS NOT NULL THEN
                           COALESCE(
                             NULLIF((SELECT SUM(pi.amount_vnd) FROM invoices pi
                                     WHERE pi.v7_order_id = i.v7_order_id
                                       AND pi.invoice_type IN ('PURCHASE','SUPPLIER')
                                       AND pi.deleted_at IS NULL AND pi.status != 'VOID'), 0),
                             NULLIF((SELECT SUM(COALESCE(r.renewal_cost_vnd, 0)) FROM renewals r
                                     WHERE r.v7_order_id = i.v7_order_id AND r.deleted_at IS NULL), 0),
                             (SELECT COALESCE(SUM(l.unit_cost_snapshot_vnd * CASE WHEN l.quantity > 0 THEN l.quantity ELSE 1 END), 0)
                              FROM v7_order_lines l WHERE l.order_id = i.v7_order_id AND l.deleted_at IS NULL),
                             0
                           )
                         WHEN i.renewal_id IS NOT NULL THEN
                           COALESCE((SELECT r.renewal_cost_vnd FROM renewals r WHERE r.id = i.renewal_id AND r.deleted_at IS NULL), 0)
                         ELSE 0
                       END
                     ELSE 0
                   END AS cogs_vnd
            FROM invoices i
            LEFT JOIN customers cu ON cu.id = i.customer_id
            LEFT JOIN suppliers sp ON sp.id = i.supplier_id
            WHERE i.deleted_at IS NULL
              AND i.status != 'VOID'
              AND i.invoice_type IN ('SALE', 'RENEWAL', 'SERVICE', 'COMMISSION')",
            r =>
            {
                var ok = TryParseYmAndDisplay(S(r, 3), out var y, out var m, out var disp);
                return (
                    Id: L(r, 0),
                    No: S(r, 1),
                    Type: S(r, 2),
                    Year: ok ? y : today.Year,
                    Month: ok ? m : today.Month,
                    DisplayDate: string.IsNullOrWhiteSpace(disp) ? S(r, 3) : disp,
                    Amount: Math.Max(0, L(r, 4)),
                    OffsetVnd: Math.Max(0, L(r, 5)),
                    Notes: S(r, 6),
                    Partner: S(r, 7),
                    Cogs: Math.Max(0, L(r, 8))
                );
            });

        // 2. Nạp các phiếu Thu/Chi trực tiếp (không phân bổ thanh toán công nợ hóa đơn, loại trừ trả tiền hàng/gia hạn NCC đã tính vào Giá vốn hàng bán)
        var directPayRows = Query(c, @"
            SELECT p.id,
                   p.payment_no,
                   p.direction,
                   COALESCE(ec.code, CASE WHEN p.direction='IN' THEN 'THU_KHAC' ELSE 'CHI_KHAC' END) AS cat_code,
                   COALESCE(ec.name, CASE WHEN p.direction='IN' THEN 'Khoản thu khác' ELSE 'Khoản chi khác' END) AS cat_name,
                   COALESCE(NULLIF(p.paid_at,''), p.created_at) AS eff_date,
                   p.amount_vnd,
                   COALESCE(NULLIF(p.payee_name,''), NULLIF(cu.name,''), NULLIF(sp.name,''), 'Nội bộ / Đối tác') AS target_name,
                   COALESCE(p.notes, '') AS notes,
                   COALESCE(p.reference_doc, '') AS ref_doc,
                   COALESCE(p.v7_order_id, 0) AS ord_id
            FROM payments p
            LEFT JOIN expense_categories ec ON ec.id = p.expense_category_id
            LEFT JOIN customers cu ON cu.id = p.customer_id
            LEFT JOIN suppliers sp ON sp.id = p.supplier_id
            WHERE p.deleted_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM payment_allocations pa WHERE pa.payment_id = p.id AND pa.deleted_at IS NULL)
              AND COALESCE(ec.code, '') NOT IN ('CHI_NCC', 'CHI_GIA_HAN_DINH_VI', 'THU_DON_LAP', 'THU_GIA_HAN', 'THU_BAN_LE_VT', 'THU_DAT_COC')",
            r =>
            {
                var ok = TryParseYmAndDisplay(S(r, 5), out var y, out var m, out var disp);
                return (
                    Id: L(r, 0),
                    PaymentNo: S(r, 1),
                    Direction: S(r, 2),
                    CatCode: S(r, 3),
                    CatName: S(r, 4),
                    Year: ok ? y : today.Year,
                    Month: ok ? m : today.Month,
                    DisplayDate: string.IsNullOrWhiteSpace(disp) ? S(r, 5) : disp,
                    Amount: Math.Max(0, L(r, 6)),
                    Target: S(r, 7),
                    Notes: S(r, 8),
                    RefDoc: S(r, 9),
                    OrderId: L(r, 10)
                );
            });

        // 2B. Nạp Phiếu Trả lại hàng bán (v7_sales_returns -> Chỉ tiêu 2.2, Giảm Giá vốn 4 & Phí trả hàng 8.1)
        var salesReturnRows = Query(c, @"
            SELECT sr.id,
                   sr.return_code,
                   sr.order_id,
                   COALESCE(o.code, '') AS order_code,
                   COALESCE(cu.name, 'Khách hàng') AS customer_name,
                   COALESCE(p.sku, '') AS product_sku,
                   COALESCE(p.name, '') AS product_name,
                   sr.quantity,
                   sr.return_amount_vnd,
                   sr.return_cogs_vnd,
                   sr.return_fee_vnd,
                   COALESCE(sr.refund_payment_id, 0),
                   COALESCE(sr.fee_payment_id, 0),
                   COALESCE(sr.invoice_id, 0),
                   COALESCE(sr.invoice_offset_delta_vnd, 0),
                   COALESCE(sr.reason, ''),
                   COALESCE(NULLIF(sr.returned_at,''), sr.created_at) AS eff_date
            FROM v7_sales_returns sr
            LEFT JOIN v7_orders o ON o.id = sr.order_id
            LEFT JOIN customers cu ON cu.id = sr.customer_id
            LEFT JOIN products p ON p.id = sr.product_id
            WHERE sr.deleted_at IS NULL",
            r =>
            {
                var ok = TryParseYmAndDisplay(S(r, 16), out var y, out var m, out var disp);
                return (
                    Id: L(r, 0),
                    ReturnCode: S(r, 1),
                    OrderId: L(r, 2),
                    OrderCode: S(r, 3),
                    CustomerName: S(r, 4),
                    ProductSku: S(r, 5),
                    ProductName: S(r, 6),
                    Quantity: L(r, 7),
                    ReturnAmount: Math.Max(0, L(r, 8)),
                    ReturnCogs: Math.Max(0, L(r, 9)),
                    ReturnFee: Math.Max(0, L(r, 10)),
                    RefundPaymentId: L(r, 11),
                    FeePaymentId: L(r, 12),
                    InvoiceId: L(r, 13),
                    InvoiceOffsetDelta: Math.Max(0, L(r, 14)),
                    Reason: S(r, 15),
                    Year: ok ? y : today.Year,
                    Month: ok ? m : today.Month,
                    DisplayDate: string.IsNullOrWhiteSpace(disp) ? S(r, 16) : disp
                );
            });

        // 2C. Nạp Phiếu Xuất hủy hàng hóa & Hao hụt kiểm kê kho (stock_writeoffs -> Chỉ tiêu Chi phí Xuất hủy hàng hóa mục 6)
        var stockWriteOffRows = Query(c, @"
            SELECT sw.id,
                   sw.writeoff_code,
                   COALESCE(w.name, 'Kho hàng') AS wh_name,
                   COALESCE(p.sku, '') AS product_sku,
                   COALESCE(p.name, '') AS product_name,
                   sw.quantity,
                   sw.unit_cost_vnd,
                   sw.total_cost_vnd,
                   COALESCE(sw.source_type, 'MANUAL_SCRAP'),
                   COALESCE(sw.reason, ''),
                   COALESCE(NULLIF(sw.occurred_at,''), sw.created_at) AS eff_date
            FROM stock_writeoffs sw
            LEFT JOIN warehouses w ON w.id = sw.warehouse_id
            LEFT JOIN products p ON p.id = sw.product_id
            WHERE sw.deleted_at IS NULL AND sw.total_cost_vnd > 0",
            r =>
            {
                var ok = TryParseYmAndDisplay(S(r, 10), out var y, out var m, out var disp);
                return (
                    Id: L(r, 0),
                    WriteOffCode: S(r, 1),
                    WarehouseName: S(r, 2),
                    ProductSku: S(r, 3),
                    ProductName: S(r, 4),
                    Quantity: L(r, 5),
                    UnitCost: Math.Max(0, L(r, 6)),
                    TotalCost: Math.Max(0, L(r, 7)),
                    SourceType: S(r, 8),
                    Reason: S(r, 9),
                    Year: ok ? y : today.Year,
                    Month: ok ? m : today.Month,
                    DisplayDate: string.IsNullOrWhiteSpace(disp) ? S(r, 10) : disp
                );
            });

        // Tập hợp ID phiếu thu/chi và mã chứng từ đã gắn trực tiếp vào v7_sales_returns / stock_writeoffs để chống nhân đôi (double-count) 100%
        var excludedPaymentIds = new HashSet<long>();
        var activeReturnCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var returnFeeOrderIds = new HashSet<long>();
        var returnOffsetByInvoiceId = new Dictionary<long, long>();
        foreach (var sr in salesReturnRows)
        {
            if (sr.RefundPaymentId > 0) excludedPaymentIds.Add(sr.RefundPaymentId);
            if (sr.FeePaymentId > 0) excludedPaymentIds.Add(sr.FeePaymentId);
            if (!string.IsNullOrWhiteSpace(sr.ReturnCode)) activeReturnCodes.Add(sr.ReturnCode);
            if (sr.ReturnFee > 0 && sr.OrderId > 0) returnFeeOrderIds.Add(sr.OrderId);
            if (sr.InvoiceId > 0 && sr.InvoiceOffsetDelta > 0)
            {
                returnOffsetByInvoiceId[sr.InvoiceId] = returnOffsetByInvoiceId.TryGetValue(sr.InvoiceId, out var curOff)
                    ? curOff + sr.InvoiceOffsetDelta
                    : sr.InvoiceOffsetDelta;
            }
        }
        var activeWriteOffCodes = new HashSet<string>(
            stockWriteOffRows.Where(x => !string.IsNullOrWhiteSpace(x.WriteOffCode)).Select(x => x.WriteOffCode),
            StringComparer.OrdinalIgnoreCase);

        var yearSet = new HashSet<int> { today.Year, effYear };
        foreach (var i in invRows) yearSet.Add(i.Year);
        foreach (var p in directPayRows) yearSet.Add(p.Year);
        foreach (var sr in salesReturnRows) yearSet.Add(sr.Year);
        foreach (var sw in stockWriteOffRows) yearSet.Add(sw.Year);
        var availableYears = yearSet.OrderByDescending(x => x).ToList();

        // Xác định danh sách cột Tháng theo chế độ người dùng chọn (thứ tự Mới -> Cũ đúng chuẩn mẫu Excel: T12.2026, T11.2026, T10.2026, T9.2026, Tổng)
        List<int> selectedMonths;
        if (effMonth.HasValue)
        {
            if (normScope == "YTD_TO_MONTH")
            {
                var activeUpTo = invRows.Where(x => x.Year == effYear && x.Month <= effMonth.Value).Select(x => x.Month)
                    .Concat(directPayRows.Where(x => x.Year == effYear && x.Month <= effMonth.Value).Select(x => x.Month))
                    .Concat(salesReturnRows.Where(x => x.Year == effYear && x.Month <= effMonth.Value).Select(x => x.Month))
                    .Concat(stockWriteOffRows.Where(x => x.Year == effYear && x.Month <= effMonth.Value).Select(x => x.Month))
                    .Append(effMonth.Value)
                    .Distinct()
                    .OrderByDescending(m => m)
                    .ToList();
                selectedMonths = activeUpTo;
            }
            else
            {
                selectedMonths = [effMonth.Value];
            }
        }
        else if (normScope == "ALL_12_MONTHS")
        {
            selectedMonths = Enumerable.Range(1, 12).OrderByDescending(m => m).ToList();
        }
        else
        {
            var activeInYear = invRows.Where(x => x.Year == effYear).Select(x => x.Month)
                .Concat(directPayRows.Where(x => x.Year == effYear).Select(x => x.Month))
                .Concat(salesReturnRows.Where(x => x.Year == effYear).Select(x => x.Month))
                .Concat(stockWriteOffRows.Where(x => x.Year == effYear).Select(x => x.Month))
                .Distinct()
                .OrderByDescending(m => m)
                .ToList();
            selectedMonths = activeInYear.Count > 0
                ? activeInYear
                : [effYear == today.Year ? today.Month : 12];
        }

        var columns = selectedMonths
            .Select(m => new FinancialPeriodColVm($"{effYear:0000}-{m:00}", $"T{m}.{effYear}", effYear, m))
            .ToList();
        var colCount = columns.Count;
        var monthToColIdx = new Dictionary<int, int>();
        for (var idx = 0; idx < colCount; idx++)
            monthToColIdx[columns[idx].Month] = idx;

        var details = new List<FinancialDetailEntryVm>();

        // Mảng tích lũy cho các chỉ tiêu cốt lõi
        var rev1 = new long[colCount];          // Doanh thu bán hàng (1)
        var disc2_1 = new long[colCount];       // Chiết khấu hóa đơn (2.1)
        var ret2_2 = new long[colCount];        // Giá trị hàng bán bị trả lại (2.2)
        var cogs4 = new long[colCount];         // Giá vốn hàng bán (4)

        // Các dòng chi phí chuẩn (đã loại bỏ dòng trùng "Chi trả lương NV", chỉ sử dụng duy nhất "Lương nhân viên")
        (string Key, string Label)[] baseExpenseDefs =
        [
            ("EXP_VOUCHER", "Chi phí voucher"),
            ("EXP_DTGH", "Phí trả ĐTGH"),
            ("EXP_CONG_LAP", "Chi công kỹ thuật / Đơn vị lắp đặt"),
            ("EXP_XUAT_HUY", "Xuất hủy hàng hóa"),
            ("EXP_DIEM", "Giá trị thanh toán bằng điểm"),
            ("EXP_VPP", "Chi phí văn phòng phẩm, công cụ dụng cụ"),
            ("EXP_GUI_HO_SO", "CP gửi hồ sơ và vận chuyển hàng hóa"),
            ("EXP_HOA_HONG", "Chi phí hoa hồng"),
            ("EXP_QUAN_LY", "Chi phí Quản lý"),
            ("EXP_XANG_CTP", "Ký quỹ xăng & Công tác phí"),
            ("EXP_LUONG", "Lương nhân viên"),
            ("EXP_BHXH", "Chi Bảo hiểm xã hội (BHXH)"),
            ("EXP_THUE_VP", "Thuê văn phòng & Điện nước, Viễn thông"),
            ("EXP_THUE_XE", "Thuê xe"),
            ("EXP_CK_TT_KH", "Chiết khấu thanh toán cho khách"),
            ("EXP_TRON_NHAP", "Chênh lệch làm tròn nhập hàng"),
            ("EXP_TRON_BAN", "Chênh lệch làm tròn bán hàng")
        ];

        var expBuckets = new Dictionary<string, (string Label, long[] Values)>(StringComparer.OrdinalIgnoreCase);
        var expOrder = new List<string>();
        foreach (var def in baseExpenseDefs)
        {
            expBuckets[def.Key] = (def.Label, new long[colCount]);
            expOrder.Add(def.Key);
        }

        void AddExpenseVal(string key, string fallbackLabel, int colIdx, long amt)
        {
            if (amt == 0) return;
            if (!expBuckets.TryGetValue(key, out var entry))
            {
                entry = (fallbackLabel, new long[colCount]);
                expBuckets[key] = entry;
                // Chèn trước 4 dòng cuối của mẫu để giữ form đẹp
                var insertAt = Math.Max(0, expOrder.Count - 4);
                expOrder.Insert(insertAt, key);
            }
            entry.Values[colIdx] += amt;
        }

        // Thu nhập khác (8) & Chi phí khác (9)
        var inc8_PhiTraHang = new long[colCount];
        var inc8_TronNhap = new long[colCount];
        var inc8_TronBan = new long[colCount];
        var inc8_CkTuNcc = new long[colCount];
        var inc8_ThuKhac = new long[colCount];
        var otherExp9 = new long[colCount];

        // A. Phân bổ Doanh thu bán hàng (1) & Giá vốn hàng bán (4) từ chứng từ SALE / RENEWAL
        foreach (var inv in invRows.Where(x => x.Year == effYear && monthToColIdx.ContainsKey(x.Month)))
        {
            var cIdx = monthToColIdx[inv.Month];
            var pLbl = columns[cIdx].Label;

            if (inv.Type is "SALE" or "RENEWAL")
            {
                rev1[cIdx] += inv.Amount;
                details.Add(new FinancialDetailEntryVm(
                    pLbl,
                    inv.DisplayDate,
                    "Doanh thu bán hàng (1)",
                    inv.Type == "RENEWAL" ? "Doanh thu gia hạn dịch vụ" : "Doanh thu bán & lắp đặt thiết bị",
                    inv.No,
                    inv.Partner,
                    inv.Amount,
                    inv.Notes));

                if (inv.Cogs > 0)
                {
                    cogs4[cIdx] += inv.Cogs;
                    details.Add(new FinancialDetailEntryVm(
                        pLbl,
                        inv.DisplayDate,
                        "Giá vốn hàng bán (4)",
                        inv.Type == "RENEWAL" ? "Giá vốn gia hạn trả NCC" : "Giá vốn thiết bị / hàng hóa xuất bán",
                        inv.No,
                        inv.Partner,
                        inv.Cogs,
                        $"Giá vốn tương ứng chứng từ {inv.No}"));
                }

                // Nếu hóa đơn có cấn trừ chiết khấu trực tiếp (loại trừ phần cấn trừ công nợ từ Phiếu trả lại hàng bán TH7-...)
                var returnOffsetOnInv = returnOffsetByInvoiceId.TryGetValue(inv.Id, out var rOff) ? rOff : 0L;
                var discountOffsetVnd = Math.Max(0, inv.OffsetVnd - returnOffsetOnInv);
                if (discountOffsetVnd > 0 &&
                    (inv.Notes.Contains("chiết khấu", StringComparison.OrdinalIgnoreCase) ||
                     inv.Notes.Contains("giảm giá", StringComparison.OrdinalIgnoreCase)))
                {
                    disc2_1[cIdx] += discountOffsetVnd;
                    details.Add(new FinancialDetailEntryVm(
                        pLbl, inv.DisplayDate, "Giảm trừ Doanh thu (2)", "Chiết khấu hóa đơn (2.1)",
                        inv.No, inv.Partner, discountOffsetVnd, inv.Notes));
                }
            }
        }

        // A2. Phân bổ Phiếu Trả lại hàng bán (v7_sales_returns -> Chỉ tiêu 2.2, Giảm Giá vốn 4 & Phí trả hàng 8.1)
        foreach (var sr in salesReturnRows.Where(x => x.Year == effYear && monthToColIdx.ContainsKey(x.Month)))
        {
            var cIdx = monthToColIdx[sr.Month];
            var pLbl = columns[cIdx].Label;
            var itemDesc = $"Đơn {sr.OrderCode} · [{sr.ProductSku}] {sr.ProductName} × {sr.Quantity:N0}" +
                           (string.IsNullOrWhiteSpace(sr.Reason) ? "" : $" — {sr.Reason}");

            if (sr.ReturnAmount > 0)
            {
                ret2_2[cIdx] += sr.ReturnAmount;
                details.Add(new FinancialDetailEntryVm(
                    pLbl, sr.DisplayDate, "Giảm trừ Doanh thu (2)", "Giá trị hàng bán bị trả lại (2.2)",
                    sr.ReturnCode, sr.CustomerName, sr.ReturnAmount, itemDesc));
            }

            if (sr.ReturnCogs > 0)
            {
                cogs4[cIdx] -= sr.ReturnCogs;
                details.Add(new FinancialDetailEntryVm(
                    pLbl, sr.DisplayDate, "Giá vốn hàng bán (4)", "Giảm giá vốn hàng bán bị trả lại nhập kho",
                    sr.ReturnCode, sr.CustomerName, -sr.ReturnCogs, $"Hoàn nhập kho giá vốn — {itemDesc}"));
            }

            if (sr.ReturnFee > 0)
            {
                inc8_PhiTraHang[cIdx] += sr.ReturnFee;
                details.Add(new FinancialDetailEntryVm(
                    pLbl, sr.DisplayDate, "Thu nhập khác (8)", "Phí trả hàng",
                    sr.ReturnCode, sr.CustomerName, sr.ReturnFee, $"Phí trả hàng thu khách — {itemDesc}"));
            }
        }

        // A3. Phân bổ Phiếu Xuất hủy hàng hóa & Hao hụt kiểm kê kho (stock_writeoffs -> Chỉ tiêu Xuất hủy hàng hóa mục 6)
        foreach (var sw in stockWriteOffRows.Where(x => x.Year == effYear && monthToColIdx.ContainsKey(x.Month)))
        {
            var cIdx = monthToColIdx[sw.Month];
            var pLbl = columns[cIdx].Label;
            var srcLabel = sw.SourceType == "STOCK_COUNT" ? "Kiểm kê hao hụt kho" : "Phiếu xuất hủy hàng hỏng";
            var swNote = $"{srcLabel}: [{sw.ProductSku}] {sw.ProductName} × {sw.Quantity:N0} × {sw.UnitCost:N0} ₫" +
                         (string.IsNullOrWhiteSpace(sw.Reason) ? "" : $" — {sw.Reason}");
            AddExpenseVal("EXP_XUAT_HUY", "Xuất hủy hàng hóa", cIdx, sw.TotalCost);
            details.Add(new FinancialDetailEntryVm(
                pLbl, sw.DisplayDate, "Chi phí (6)", "Xuất hủy hàng hóa",
                sw.WriteOffCode, sw.WarehouseName, sw.TotalCost, swNote));
        }

        // B. Đối chiếu Công lắp kỹ thuật (SERVICE vs CHI_CONG_LAP) & Hoa hồng NVBH (COMMISSION vs CHI_HOA_HONG) theo từng cột tháng để không cộng trùng
        for (var cIdx = 0; cIdx < colCount; cIdx++)
        {
            var m = columns[cIdx].Month;
            var pLbl = columns[cIdx].Label;

            var srvInvs = invRows.Where(x => x.Year == effYear && x.Month == m && x.Type == "SERVICE").ToList();
            var srvCash = directPayRows.Where(x => x.Year == effYear && x.Month == m && x.Direction == "OUT" && x.CatCode == "CHI_CONG_LAP").ToList();
            var srvInvSum = srvInvs.Sum(x => x.Amount);
            var srvCashSum = srvCash.Sum(x => x.Amount);
            var effTechFee = Math.Max(srvInvSum, srvCashSum);
            if (effTechFee > 0)
            {
                AddExpenseVal("EXP_CONG_LAP", "Chi công kỹ thuật / Đơn vị lắp đặt", cIdx, effTechFee);
                if (srvInvSum >= srvCashSum)
                {
                    foreach (var si in srvInvs)
                        details.Add(new FinancialDetailEntryVm(pLbl, si.DisplayDate, "Chi phí (6)", "Chi công kỹ thuật / Đơn vị lắp đặt", si.No, si.Partner, si.Amount, si.Notes));
                }
                else
                {
                    foreach (var sc in srvCash)
                        details.Add(new FinancialDetailEntryVm(pLbl, sc.DisplayDate, "Chi phí (6)", "Chi công kỹ thuật / Đơn vị lắp đặt", sc.PaymentNo, sc.Target, sc.Amount, sc.Notes));
                }
            }

            var comInvs = invRows.Where(x => x.Year == effYear && x.Month == m && x.Type == "COMMISSION").ToList();
            var comCash = directPayRows.Where(x => x.Year == effYear && x.Month == m && x.Direction == "OUT" && x.CatCode == "CHI_HOA_HONG").ToList();
            var comInvSum = comInvs.Sum(x => x.Amount);
            var comCashSum = comCash.Sum(x => x.Amount);
            var effCommFee = Math.Max(comInvSum, comCashSum);
            if (effCommFee > 0)
            {
                AddExpenseVal("EXP_HOA_HONG", "Chi phí hoa hồng", cIdx, effCommFee);
                if (comInvSum >= comCashSum)
                {
                    foreach (var ci in comInvs)
                        details.Add(new FinancialDetailEntryVm(pLbl, ci.DisplayDate, "Chi phí (6)", "Chi phí hoa hồng", ci.No, ci.Partner, ci.Amount, ci.Notes));
                }
                else
                {
                    foreach (var cc in comCash)
                        details.Add(new FinancialDetailEntryVm(pLbl, cc.DisplayDate, "Chi phí (6)", "Chi phí hoa hồng", cc.PaymentNo, cc.Target, cc.Amount, cc.Notes));
                }
            }
        }

        static bool ReferencesAnyDocCode(string refDoc, string notes, HashSet<string> docCodes)
        {
            if (docCodes.Count == 0) return false;
            if (!string.IsNullOrWhiteSpace(refDoc) && docCodes.Contains(refDoc.Trim())) return true;
            foreach (var dc in docCodes)
            {
                if ((!string.IsNullOrWhiteSpace(refDoc) && refDoc.Contains(dc, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(notes) && notes.Contains(dc, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            return false;
        }

        // C. Phân bổ toàn bộ các Phiếu Thu / Chi trực tiếp còn lại vào đúng chỉ tiêu (2), (6), (8), (9) — chống trùng 100% với Phiếu Trả hàng & Xuất hủy
        foreach (var p in directPayRows.Where(x => x.Year == effYear && monthToColIdx.ContainsKey(x.Month)))
        {
            if (p.Direction == "OUT" && p.CatCode is "CHI_CONG_LAP" or "CHI_HOA_HONG")
                continue; // Đã đối chiếu chống trùng ở bước B

            // Loại bỏ mọi phiếu thu/chi đã gắn trực tiếp hoặc tham chiếu tới Phiếu trả hàng TH7-... để không bị nhân đôi (2.2) hoặc Phí trả hàng (8.1)
            if (excludedPaymentIds.Contains(p.Id) || ReferencesAnyDocCode(p.RefDoc, p.Notes, activeReturnCodes))
                continue;

            var cIdx = monthToColIdx[p.Month];
            var pLbl = columns[cIdx].Label;
            var code = p.CatCode.ToUpperInvariant();
            var nmLower = p.CatName.ToLowerInvariant();
            var noteLower = p.Notes.ToLowerInvariant();

            if (p.Direction == "OUT")
            {
                if (code == "CHI_XUAT_HUY_HANG" || nmLower.Contains("xuất hủy"))
                {
                    if (ReferencesAnyDocCode(p.RefDoc, p.Notes, activeWriteOffCodes))
                        continue; // Đã kết chuyển giá vốn qua stock_writeoffs ở bước A3
                    AddExpenseVal("EXP_XUAT_HUY", "Xuất hủy hàng hóa", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Xuất hủy hàng hóa", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "CHI_KH_HOAN_TIEN")
                {
                    if (noteLower.Contains("chiết khấu thanh toán"))
                    {
                        AddExpenseVal("EXP_CK_TT_KH", "Chiết khấu thanh toán cho khách", cIdx, p.Amount);
                        details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Chiết khấu thanh toán cho khách", p.PaymentNo, p.Target, p.Amount, p.Notes));
                    }
                    else if (noteLower.Contains("chiết khấu") || noteLower.Contains("giảm giá"))
                    {
                        disc2_1[cIdx] += p.Amount;
                        details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Giảm trừ Doanh thu (2)", "Chiết khấu hóa đơn (2.1)", p.PaymentNo, p.Target, p.Amount, p.Notes));
                    }
                    else
                    {
                        ret2_2[cIdx] += p.Amount;
                        details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Giảm trừ Doanh thu (2)", "Giá trị hàng bán bị trả lại (2.2)", p.PaymentNo, p.Target, p.Notes != "" ? p.Amount : p.Amount, p.Notes));
                    }
                }
                else if (code == "CHI_KHAC")
                {
                    otherExp9[cIdx] += p.Amount;
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí khác (9)", p.CatName, p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "CHI_THUE_XE" || nmLower.Contains("thuê xe"))
                {
                    AddExpenseVal("EXP_THUE_XE", "Thuê xe", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Thuê xe", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "CHI_VOUCHER" || nmLower.Contains("voucher"))
                {
                    AddExpenseVal("EXP_VOUCHER", "Chi phí voucher", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Chi phí voucher", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "CHI_PHI_DTGH" || nmLower.Contains("đtgh") || nmLower.Contains("đối tác giao hàng"))
                {
                    AddExpenseVal("EXP_DTGH", "Phí trả ĐTGH", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Phí trả ĐTGH", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "CHI_THANH_TOAN_DIEM" || nmLower.Contains("bằng điểm"))
                {
                    AddExpenseVal("EXP_DIEM", "Giá trị thanh toán bằng điểm", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Giá trị thanh toán bằng điểm", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "CHI_LECH_TRON_NHAP" || (nmLower.Contains("làm tròn") && nmLower.Contains("nhập")))
                {
                    AddExpenseVal("EXP_TRON_NHAP", "Chênh lệch làm tròn nhập hàng", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Chênh lệch làm tròn nhập hàng", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "CHI_LECH_TRON_BAN" || (nmLower.Contains("làm tròn") && nmLower.Contains("bán")))
                {
                    AddExpenseVal("EXP_TRON_BAN", "Chênh lệch làm tròn bán hàng", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Chênh lệch làm tròn bán hàng", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code is "CHI_CHI_PHI_GUI_HO_SO" or "CHI_VAN_CHUYEN" || nmLower.Contains("gửi hồ sơ") || nmLower.Contains("vận chuyển"))
                {
                    AddExpenseVal("EXP_GUI_HO_SO", "CP gửi hồ sơ và vận chuyển hàng hóa", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "CP gửi hồ sơ và vận chuyển hàng hóa", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "CHI_CHI_PHI_QUAN_LY" || nmLower.Contains("quản lý"))
                {
                    AddExpenseVal("EXP_QUAN_LY", "Chi phí Quản lý", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Chi phí Quản lý", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code is "CHI_LUONG_NHAN_VIEN" or "CHI_LUONG_THUONG" || nmLower.Contains("lương"))
                {
                    AddExpenseVal("EXP_LUONG", "Lương nhân viên", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Lương nhân viên", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "CHI_CHI_BAO_HIEM_XA_HO" || nmLower.Contains("bảo hiểm") || nmLower.Contains("bhxh"))
                {
                    AddExpenseVal("EXP_BHXH", "Chi Bảo hiểm xã hội (BHXH)", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Chi Bảo hiểm xã hội (BHXH)", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code is "CHI_THUE_VAN_PHONG" or "CHI_THANH_TOAN_TIEN_DI" or "CHI_SIM_SERVER" || nmLower.Contains("thuê văn phòng") || nmLower.Contains("điện thoại"))
                {
                    AddExpenseVal("EXP_THUE_VP", "Thuê văn phòng & Điện nước, Viễn thông", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Thuê văn phòng & Điện nước, Viễn thông", p.PaymentNo, p.Target, p.Amount, $"{p.CatName}: {p.Notes}".Trim(' ', ':')));
                }
                else if (code == "CHI_VAN_PHONG" || nmLower.Contains("văn phòng phẩm") || nmLower.Contains("dụng cụ"))
                {
                    AddExpenseVal("EXP_VPP", "Chi phí văn phòng phẩm, công cụ dụng cụ", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Chi phí văn phòng phẩm, công cụ dụng cụ", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "CHI_CONG_TAC_PHI" || nmLower.Contains("xăng") || nmLower.Contains("công tác"))
                {
                    AddExpenseVal("EXP_XANG_CTP", "Ký quỹ xăng & Công tác phí", cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", "Ký quỹ xăng & Công tác phí", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else
                {
                    AddExpenseVal($"EXP_DYN_{code}", p.CatName, cIdx, p.Amount);
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Chi phí (6)", p.CatName, p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
            }
            else if (p.Direction == "IN")
            {
                if (code == "THU_HOAN_NCC" || nmLower.Contains("nhà cung cấp") || nmLower.Contains("ncc"))
                {
                    inc8_CkTuNcc[cIdx] += p.Amount;
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Thu nhập khác (8)", "Chiết khấu thanh toán từ NCC", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "THU_PHI_TRA_HANG" || nmLower.Contains("trả hàng"))
                {
                    // Chống double dữ liệu: Nếu đơn hàng của phiếu thu này đã được ghi nhận Phí trả hàng trong v7_sales_returns thì bỏ qua không cộng lại
                    if (p.OrderId > 0 && returnFeeOrderIds.Contains(p.OrderId))
                        continue;
                    inc8_PhiTraHang[cIdx] += p.Amount;
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Thu nhập khác (8)", "Phí trả hàng", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "THU_LECH_TRON_NHAP" || (nmLower.Contains("làm tròn") && nmLower.Contains("nhập")))
                {
                    inc8_TronNhap[cIdx] += p.Amount;
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Thu nhập khác (8)", "Chênh lệch làm tròn nhập hàng", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else if (code == "THU_LECH_TRON_BAN" || (nmLower.Contains("làm tròn") && nmLower.Contains("bán")))
                {
                    inc8_TronBan[cIdx] += p.Amount;
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Thu nhập khác (8)", "Chênh lệch làm tròn bán hàng", p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
                else
                {
                    inc8_ThuKhac[cIdx] += p.Amount;
                    details.Add(new FinancialDetailEntryVm(pLbl, p.DisplayDate, "Thu nhập khác (8)", p.CatName, p.PaymentNo, p.Target, p.Amount, p.Notes));
                }
            }
        }

        // D. Tính toán chính xác các dòng công thức tổng hợp (2), (3), (5), (6), (7), (8), (10)
        var ded2 = new long[colCount];
        var netRev3 = new long[colCount];
        var grossProf5 = new long[colCount];
        var totalExp6 = new long[colCount];
        var opProf7 = new long[colCount];
        var totalOtherInc8 = new long[colCount];
        var netProf10 = new long[colCount];

        for (var cIdx = 0; cIdx < colCount; cIdx++)
        {
            ded2[cIdx] = disc2_1[cIdx] + ret2_2[cIdx];
            netRev3[cIdx] = rev1[cIdx] - ded2[cIdx];
            grossProf5[cIdx] = netRev3[cIdx] - cogs4[cIdx];

            long sumExpCol = 0;
            foreach (var k in expOrder)
                sumExpCol += expBuckets[k].Values[cIdx];
            totalExp6[cIdx] = sumExpCol;

            opProf7[cIdx] = grossProf5[cIdx] - totalExp6[cIdx];
            totalOtherInc8[cIdx] = inc8_PhiTraHang[cIdx] + inc8_TronNhap[cIdx] + inc8_TronBan[cIdx] + inc8_CkTuNcc[cIdx] + inc8_ThuKhac[cIdx];
            netProf10[cIdx] = (opProf7[cIdx] + totalOtherInc8[cIdx]) - otherExp9[cIdx];
        }

        static FinancialStatementLineVm MakeLine(string code, string label, int level, bool isMajor, bool isHighlightNet, long[] vals)
            => new(code, label, level, isMajor, isHighlightNet, (long[])vals.Clone(), vals.Sum());

        var lines = new List<FinancialStatementLineVm>
        {
            MakeLine("1", "Doanh thu bán hàng (1)", 0, true, false, rev1),
            MakeLine("2", "Giảm trừ Doanh thu (2 = 2.1+2.2)", 0, true, false, ded2),
            MakeLine("2.1", "Chiết khấu hóa đơn (2.1)", 1, false, false, disc2_1),
            MakeLine("2.2", "Giá trị hàng bán bị trả lại (2.2)", 1, false, false, ret2_2),
            MakeLine("3", "Doanh thu thuần (3=1-2)", 0, true, true, netRev3),
            MakeLine("4", "Giá vốn hàng bán (4)", 0, true, false, cogs4),
            MakeLine("5", "Lợi nhuận gộp về bán hàng (5=3-4)", 0, true, true, grossProf5),
            MakeLine("6", "Chi phí (6)", 0, true, false, totalExp6)
        };

        foreach (var k in expOrder)
        {
            var b = expBuckets[k];
            lines.Add(MakeLine(k, b.Label, 1, false, false, b.Values));
        }

        lines.Add(MakeLine("7", "Lợi nhuận từ hoạt động kinh doanh (7=5-6)", 0, true, true, opProf7));
        lines.Add(MakeLine("8", "Thu nhập khác (8)", 0, true, false, totalOtherInc8));
        lines.Add(MakeLine("8.1", "Phí trả hàng", 1, false, false, inc8_PhiTraHang));
        lines.Add(MakeLine("8.2", "Chênh lệch làm tròn nhập hàng", 1, false, false, inc8_TronNhap));
        lines.Add(MakeLine("8.3", "Chênh lệch làm tròn bán hàng", 1, false, false, inc8_TronBan));
        lines.Add(MakeLine("8.4", "Chiết khấu thanh toán từ NCC", 1, false, false, inc8_CkTuNcc));
        if (inc8_ThuKhac.Any(x => x != 0))
            lines.Add(MakeLine("8.5", "Khoản thu nhập khác", 1, false, false, inc8_ThuKhac));

        lines.Add(MakeLine("9", "Chi phí khác (9)", 0, true, false, otherExp9));
        lines.Add(MakeLine("10", "Lợi nhuận thuần (10=(7+8)-9)", 0, true, true, netProf10));

        return new FinancialIncomeStatementVm(
            AvailableYears: availableYears,
            SelectedYear: effYear,
            SelectedMonth: effMonth,
            ScopeMode: normScope,
            BranchName: effBranch,
            GeneratedAtDisplay: VnDateTimeHelper.NowVn.ToString("dd/MM/yyyy HH:mm"),
            Columns: columns,
            Lines: lines,
            DetailEntries: details
                .OrderByDescending(d => d.PeriodLabel)
                .ThenBy(d => d.SectionLabel)
                .ThenByDescending(d => d.AmountVnd)
                .ToList());
    }

    public List<ProductVm> Products()
    {
        using var c = Open();
        return Query(c, @"SELECT p.id,p.sku,p.name,g.name,
            COALESCE(NULLIF(p.base_cost_vnd,0),(SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp WHERE gp.product_id=p.id AND gp.deleted_at IS NULL AND gp.unit_cost_vnd>0 ORDER BY gp.effective_from DESC,gp.id DESC LIMIT 1),0),
            COALESCE(p.renewal_fee_vnd, 0),
            COALESCE(p.install_fee_vnd, 0),
            p.warranty_months,p.is_serialized,
            CASE
              WHEN COALESCE(m.product_kind,'GOODS') <> 'GOODS' THEN 0
              WHEN p.is_serialized = 1 THEN
                (SELECT COUNT(*) FROM stock_units u WHERE u.product_id=p.id AND u.status='IN_STOCK' AND u.deleted_at IS NULL)
                + COALESCE((SELECT SUM(qm.delta_qty) FROM quantity_movements qm WHERE qm.product_id=p.id AND qm.deleted_at IS NULL), 0)
              ELSE
                COALESCE((SELECT SUM(qm.delta_qty) FROM quantity_movements qm WHERE qm.product_id=p.id AND qm.deleted_at IS NULL), 0)
            END,
            COALESCE(m.product_kind,'GOODS')
            FROM products p JOIN product_groups g ON g.id=p.group_id
            LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
            WHERE p.is_active=1 AND p.deleted_at IS NULL ORDER BY p.id DESC",
          r => new ProductVm(L(r,0),S(r,1),S(r,2),S(r,3),L(r,4),L(r,5),L(r,6),(int)L(r,7),L(r,8)==1,L(r,9),S(r,10)));
    }

    public List<ProductStockSummaryVm> ProductStockSummaries(long? warehouseId = null)
    {
        using var c = Open();
        var w = warehouseId is > 0 ? warehouseId.Value : 0;
        return Query(c, @"SELECT p.id, p.sku, p.name, p.is_serialized, COALESCE(m.product_kind,'GOODS'),
            CASE
              WHEN p.is_serialized = 1 THEN
                (SELECT COUNT(*) FROM stock_units u WHERE u.product_id=p.id AND u.status='IN_STOCK' AND u.deleted_at IS NULL AND ($w=0 OR u.warehouse_id=$w))
                + COALESCE((SELECT SUM(qm.delta_qty) FROM quantity_movements qm WHERE qm.product_id=p.id AND qm.deleted_at IS NULL AND ($w=0 OR qm.warehouse_id=$w)), 0)
              ELSE
                COALESCE((SELECT SUM(qm.delta_qty) FROM quantity_movements qm WHERE qm.product_id=p.id AND qm.deleted_at IS NULL AND ($w=0 OR qm.warehouse_id=$w)), 0)
            END AS in_stock_qty,
            CASE
              WHEN p.is_serialized = 1 THEN
                (SELECT COUNT(*) FROM stock_units u WHERE u.product_id=p.id AND u.status IN ('CONSIGNED','TECHNICIAN') AND u.deleted_at IS NULL)
              ELSE
                MAX(0, COALESCE((SELECT ABS(SUM(qm.delta_qty)) FROM quantity_movements qm WHERE qm.product_id=p.id AND qm.ref_type='V7_CONSIGN_OUT' AND qm.deleted_at IS NULL AND ($w=0 OR qm.warehouse_id=$w)), 0)
                       - COALESCE((SELECT SUM(qm2.delta_qty) FROM quantity_movements qm2 WHERE qm2.product_id=p.id AND qm2.ref_type='V7_CONSIGN_RETURN' AND qm2.deleted_at IS NULL AND ($w=0 OR qm2.warehouse_id=$w)), 0)
                       - COALESCE((SELECT SUM(l.quantity) FROM v7_order_lines l JOIN v7_orders o ON o.id=l.order_id WHERE l.product_id=p.id AND o.order_kind='CONSIGNMENT' AND l.consignment_line_status='INSTALLED' AND l.deleted_at IS NULL AND o.deleted_at IS NULL AND ($w=0 OR COALESCE(o.warehouse_id,0)=$w)), 0))
            END AS consigned_tech_qty,
            CASE
              WHEN p.is_serialized = 1 THEN
                (SELECT COUNT(*) FROM stock_units u WHERE u.product_id=p.id AND u.status='INSTALLED' AND u.deleted_at IS NULL)
              ELSE
                MAX(0, COALESCE((SELECT ABS(SUM(qm.delta_qty)) FROM quantity_movements qm WHERE qm.product_id=p.id AND qm.movement_type='ISSUE' AND COALESCE(qm.ref_type,'')<>'V7_CONSIGN_OUT' AND qm.deleted_at IS NULL AND ($w=0 OR qm.warehouse_id=$w)), 0)
                       + COALESCE((SELECT SUM(l.quantity) FROM v7_order_lines l JOIN v7_orders o ON o.id=l.order_id WHERE l.product_id=p.id AND o.order_kind='CONSIGNMENT' AND l.consignment_line_status='INSTALLED' AND l.deleted_at IS NULL AND o.deleted_at IS NULL AND ($w=0 OR COALESCE(o.warehouse_id,0)=$w)), 0)
                       - COALESCE((SELECT SUM(qm2.delta_qty) FROM quantity_movements qm2 WHERE qm2.product_id=p.id AND qm2.ref_type='V7_ORDER_CANCEL' AND qm2.deleted_at IS NULL AND ($w=0 OR qm2.warehouse_id=$w)), 0))
            END AS installed_qty,
            (SELECT COUNT(DISTINCT o.id) FROM v7_orders o LEFT JOIN v7_order_lines l ON l.order_id=o.id AND l.deleted_at IS NULL
             WHERE o.deleted_at IS NULL AND o.status='COMPLETED' AND (o.product_id=p.id OR l.product_id=p.id)) AS completed_order_count
            FROM products p
            LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
            WHERE p.is_active=1 AND p.deleted_at IS NULL AND COALESCE(m.product_kind,'GOODS')='GOODS'
            ORDER BY p.sku",
            r => new ProductStockSummaryVm(L(r,0),S(r,1),S(r,2),L(r,3)==1,S(r,4),L(r,5),L(r,6),L(r,7),L(r,8)),
            ("$w", w));
    }

    public List<ProductImeiDetailVm> ProductImeiDetails(long productId)
    {
        if (productId <= 0) return [];
        using var c = Open();
        return Query(c, @"
            SELECT u.id,
                   u.imei,
                   u.status,
                   CASE WHEN u.status='IN_STOCK' THEN COALESCE(w.name,'Kho mặc định')
                        WHEN u.status='CONSIGNED' THEN COALESCE(NULLIF(u.consigned_holder_name,''), cw.name, c.name, '-')
                        WHEN u.status='TECHNICIAN' THEN COALESCE(NULLIF(u.consigned_holder_name,''), e.full_name, '-')
                        WHEN u.status IN ('INSTALLED','WARRANTY') THEN COALESCE(cw.name, c.name, '-')
                        ELSE 'NCC' END AS holder,
                   COALESCE(NULLIF(a.plate_no,''),
                            (SELECT COALESCE(l2.plate_no,'') FROM v7_order_lines l2 JOIN v7_orders o2 ON o2.id=l2.order_id
                             WHERE l2.stock_unit_id=u.id AND l2.deleted_at IS NULL AND o2.deleted_at IS NULL AND o2.status<>'CANCELLED'
                             ORDER BY CASE WHEN o2.order_kind<>'CONSIGNMENT' THEN 0 ELSE 1 END, l2.id DESC LIMIT 1), '') AS plate_no,
                   COALESCE((SELECT o3.code FROM v7_orders o3 WHERE o3.id=a.v7_order_id AND o3.deleted_at IS NULL LIMIT 1),
                            CASE WHEN u.status IN ('CONSIGNED','TECHNICIAN') AND u.consigned_order_id IS NOT NULL
                                 THEN (SELECT ok.code FROM v7_orders ok WHERE ok.id=u.consigned_order_id AND ok.deleted_at IS NULL LIMIT 1)
                                 ELSE NULL END,
                            CASE WHEN u.status IN ('CONSIGNED','TECHNICIAN')
                                 THEN (SELECT o2.code FROM v7_order_lines l2 JOIN v7_orders o2 ON o2.id=l2.order_id
                                       WHERE l2.stock_unit_id=u.id AND l2.deleted_at IS NULL AND o2.deleted_at IS NULL AND o2.status<>'CANCELLED'
                                       ORDER BY CASE WHEN o2.order_kind='CONSIGNMENT' THEN 0 ELSE 1 END, l2.id DESC LIMIT 1)
                                 ELSE (SELECT o2.code FROM v7_order_lines l2 JOIN v7_orders o2 ON o2.id=l2.order_id
                                       WHERE l2.stock_unit_id=u.id AND l2.deleted_at IS NULL AND o2.deleted_at IS NULL AND o2.status<>'CANCELLED'
                                       ORDER BY CASE WHEN o2.order_kind<>'CONSIGNMENT' THEN 0 ELSE 1 END, l2.id DESC LIMIT 1)
                            END, '') AS order_code,
                   COALESCE((SELECT tx.code FROM inventory_transaction_lines tl JOIN inventory_transactions tx ON tx.id=tl.transaction_id
                             WHERE tl.stock_unit_id=u.id AND tl.deleted_at IS NULL AND tx.deleted_at IS NULL AND tx.movement_type='RECEIVE'
                             ORDER BY tl.id DESC LIMIT 1), '') AS recv_code,
                   COALESCE(a.activated_at, ''),
                   COALESCE(a.expires_at, ''),
                   COALESCE(u.updated_at, ''),
                   CASE WHEN u.status='INSTALLED' AND a.id IS NULL
                             AND EXISTS (SELECT 1 FROM v7_order_lines l3 JOIN v7_orders o3 ON o3.id=l3.order_id
                                         WHERE l3.stock_unit_id=u.id AND (l3.imei IS NULL OR TRIM(l3.imei)='')
                                           AND l3.deleted_at IS NULL AND o3.deleted_at IS NULL AND o3.status='COMPLETED')
                        THEN 1 ELSE 0 END AS is_pending_slot,
                   COALESCE(NULLIF(u.notes,''),
                            NULLIF(a.notes,''),
                            (SELECT COALESCE(o4.notes,'') FROM v7_order_lines l4 JOIN v7_orders o4 ON o4.id=l4.order_id
                             WHERE l4.stock_unit_id=u.id AND l4.deleted_at IS NULL AND o4.deleted_at IS NULL AND o4.status<>'CANCELLED'
                             ORDER BY l4.id DESC LIMIT 1),
                            (SELECT tx2.notes FROM inventory_transaction_lines tl2 JOIN inventory_transactions tx2 ON tx2.id=tl2.transaction_id
                             WHERE tl2.stock_unit_id=u.id AND tl2.deleted_at IS NULL AND tx2.deleted_at IS NULL
                             ORDER BY tl2.id DESC LIMIT 1), '') AS notes,
                   u.warehouse_id,
                   CASE WHEN u.status='INSTALLED'
                             OR a.id IS NOT NULL
                             OR EXISTS (SELECT 1 FROM v7_order_lines l5 JOIN v7_orders o5 ON o5.id=l5.order_id
                                        WHERE l5.stock_unit_id=u.id AND l5.deleted_at IS NULL AND o5.deleted_at IS NULL AND o5.status='COMPLETED')
                        THEN 1 ELSE 0 END AS has_completed_order
            FROM stock_units u
            LEFT JOIN warehouses w ON w.id=u.warehouse_id
            LEFT JOIN customers c ON c.id=u.customer_id
            LEFT JOIN warehouses cw ON cw.name=c.name AND cw.deleted_at IS NULL
            LEFT JOIN employees e ON e.id=u.employee_id
            LEFT JOIN activations a ON a.stock_unit_id=u.id AND a.deleted_at IS NULL
            WHERE u.product_id=$p AND u.deleted_at IS NULL
            ORDER BY CASE u.status WHEN 'IN_STOCK' THEN 0 WHEN 'CONSIGNED' THEN 1 WHEN 'TECHNICIAN' THEN 2 ELSE 3 END,
                     u.id DESC",
            r => new ProductImeiDetailVm(
                L(r, 0), S(r, 1), S(r, 2), S(r, 3), S(r, 4), S(r, 5),
                S(r, 6), S(r, 7), S(r, 8), S(r, 9), L(r, 10) == 1, S(r, 11),
                r.IsDBNull(12) ? null : L(r, 12), L(r, 13) == 1),
            ("$p", productId));
    }

    public (List<ProductQtyLocationVm> Locations, List<ProductQtyMovementVm> Movements) ProductQuantityDetails(long productId)
    {
        if (productId <= 0) return ([], []);
        using var c = Open();
        var locs = Query(c, @"
            SELECT COALESCE(w.code,''), COALESCE(w.name,'Kho'), COALESCE(l.code,''), COALESCE(l.name,'Vị trí'),
                   COALESCE(SUM(q.delta_qty), 0) AS qty, w.id, l.id
            FROM quantity_movements q
            JOIN warehouses w ON w.id=q.warehouse_id
            JOIN warehouse_locations l ON l.id=q.location_id
            WHERE q.product_id=$p AND q.deleted_at IS NULL AND w.deleted_at IS NULL
            GROUP BY w.id, l.id
            ORDER BY qty DESC, w.name, l.code",
            r => new ProductQtyLocationVm(S(r, 0), S(r, 1), S(r, 2), S(r, 3), L(r, 4), L(r, 5), L(r, 6)),
            ("$p", productId));

        var moves = Query(c, @"
            SELECT q.id,
                   COALESCE(q.occurred_at,''),
                   COALESCE(q.document_no,''),
                   COALESCE(w.name,'Kho'),
                   COALESCE(l.name,'Vị trí'),
                   q.delta_qty,
                   COALESCE(q.movement_type,''),
                   CASE WHEN q.ref_type IN ('V7_ORDER','V7_ORDER_CANCEL','V7_CONSIGN_OUT','V7_CONSIGN_RETURN') AND q.ref_id IS NOT NULL
                        THEN COALESCE((SELECT o.code FROM v7_orders o WHERE o.id=q.ref_id LIMIT 1), '')
                        ELSE '' END AS order_code,
                   COALESCE(q.note,''),
                   q.warehouse_id,
                   q.location_id,
                   CASE WHEN q.ref_type IN ('V7_ORDER','V7_ORDER_CANCEL','V7_CONSIGN_OUT','V7_CONSIGN_RETURN') AND q.ref_id IS NOT NULL
                        THEN COALESCE((SELECT o.status FROM v7_orders o WHERE o.id=q.ref_id AND o.deleted_at IS NULL LIMIT 1), '')
                        ELSE '' END AS order_status
            FROM quantity_movements q
            LEFT JOIN warehouses w ON w.id=q.warehouse_id
            LEFT JOIN warehouse_locations l ON l.id=q.location_id
            WHERE q.product_id=$p AND q.deleted_at IS NULL
            ORDER BY q.id DESC",
            r => {
                var ordStatus = S(r, 11);
                return new ProductQtyMovementVm(
                    L(r, 0), S(r, 1), S(r, 2), S(r, 3), S(r, 4), L(r, 5),
                    S(r, 6), S(r, 7), S(r, 8), L(r, 9), L(r, 10), ordStatus,
                    string.Equals(ordStatus, "COMPLETED", StringComparison.OrdinalIgnoreCase));
            },
            ("$p", productId));

        return (locs, moves);
    }

    public List<(long Id, long WarehouseId, string WarehouseName, string Code, string Name)> AllWarehouseLocations()
    {
        using var c = Open();
        return Query(c, @"SELECT l.id, l.warehouse_id, w.name, l.code, l.name
            FROM warehouse_locations l
            JOIN warehouses w ON w.id=l.warehouse_id
            WHERE l.is_active=1 AND l.deleted_at IS NULL AND w.deleted_at IS NULL
            ORDER BY w.id, CASE WHEN l.code='MAIN' THEN 0 ELSE 1 END, l.code",
            r => (L(r, 0), L(r, 1), S(r, 2), S(r, 3), S(r, 4)));
    }

    public List<(long Id, string Name)> Warehouses()
    {
        using var c = Open();
        return Query(c, "SELECT id,name FROM warehouses WHERE deleted_at IS NULL ORDER BY id", r => (L(r,0),S(r,1)));
    }

    public List<(long Id, string Name)> Technicians()
    {
        using var c = Open();
        return Query(c, "SELECT id,full_name FROM employees WHERE is_active=1 AND deleted_at IS NULL ORDER BY id", r => (L(r,0),S(r,1)));
    }

    public List<(long Id, string Name)> Suppliers()
    {
        using var c = Open();
        return Query(c, "SELECT id,name FROM suppliers WHERE deleted_at IS NULL ORDER BY id", r => (L(r,0),S(r,1)));
    }

    public List<CustomerVm> Customers()
    {
        using var c = Open();
        return Query(c, @"SELECT c.id,c.code,c.name,
            CASE
                WHEN sg.id IS NOT NULL THEN COALESCE(g.name,'') || ' › ' || sg.name
                WHEN pg.id IS NOT NULL THEN pg.name || ' › ' || COALESCE(g.name,'')
                ELSE COALESCE(g.name,'-')
            END,
            COALESCE(s.code||' — '||s.full_name, NULLIF(c.source_name,''), ''),
            c.phone,c.address,COALESCE(c.representative_name,''),c.seller_id
            FROM customers c
            LEFT JOIN customer_groups g ON g.id=c.group_id
            LEFT JOIN customer_groups pg ON pg.id=g.parent_id
            LEFT JOIN customer_groups sg ON sg.id=c.sub_group_id AND sg.deleted_at IS NULL
            LEFT JOIN v7_sellers s ON s.id=c.seller_id
            WHERE c.deleted_at IS NULL ORDER BY c.id DESC",
          r => new CustomerVm(L(r,0),S(r,1),S(r,2),S(r,3),S(r,4),S(r,5),S(r,6),S(r,7),r.IsDBNull(8) ? null : L(r,8)));
    }

    public List<SellerChoiceVm> SellerChoices()
    {
        using var c = Open();
        return Query(c, @"SELECT id, code, full_name, COALESCE(phone,''), COALESCE(department,'Kinh doanh / Sale'),
            COALESCE(order_commission_vnd,0), COALESCE(renewal_commission_vnd,0)
            FROM v7_sellers WHERE is_active=1 AND deleted_at IS NULL ORDER BY id ASC, full_name ASC",
            r => new SellerChoiceVm(L(r,0), S(r,1), S(r,2), S(r,3), S(r,4), L(r,5), L(r,6)));
    }

    public List<StockVm> Stock()
    {
        using var c = Open();
        return Query(c, @"SELECT u.id,u.imei,p.sku,p.name,u.status,
         CASE WHEN u.status='IN_STOCK' THEN COALESCE(w.name,'-')
              WHEN u.status='CONSIGNED' THEN COALESCE(NULLIF(u.consigned_holder_name,''),cw.name,c.name,'-')
              WHEN u.status='TECHNICIAN' THEN COALESCE(NULLIF(u.consigned_holder_name,''),e.full_name,'-')
              WHEN u.status IN ('INSTALLED','WARRANTY') THEN COALESCE(cw.name,c.name,'-')
              ELSE 'NCC' END,
         u.updated_at,u.product_id,u.warehouse_id,
         COALESCE(
           NULLIF(u.notes,''),
           CASE WHEN u.status IN ('CONSIGNED','TECHNICIAN') AND u.consigned_order_id IS NOT NULL
                THEN (SELECT 'Đơn ký gửi ' || ok.code || CASE WHEN COALESCE(ok.notes,'')<>'' THEN ' · ' || ok.notes ELSE '' END FROM v7_orders ok WHERE ok.id=u.consigned_order_id AND ok.deleted_at IS NULL LIMIT 1)
                ELSE NULL END,
           (SELECT tx.notes FROM inventory_transaction_lines tl JOIN inventory_transactions tx ON tx.id=tl.transaction_id
            WHERE tl.stock_unit_id=u.id AND tl.deleted_at IS NULL AND tx.deleted_at IS NULL ORDER BY tl.id DESC LIMIT 1), '')
         FROM stock_units u JOIN products p ON p.id=u.product_id
         LEFT JOIN warehouses w ON w.id=u.warehouse_id LEFT JOIN customers c ON c.id=u.customer_id
         LEFT JOIN warehouses cw ON cw.name=c.name AND cw.deleted_at IS NULL
         LEFT JOIN employees e ON e.id=u.employee_id
         WHERE u.deleted_at IS NULL
         ORDER BY CASE WHEN u.status='IN_STOCK' THEN 0 ELSE 1 END, u.id DESC",
          r => new StockVm(L(r,0),S(r,1),S(r,2),S(r,3),S(r,4),S(r,5),S(r,6),L(r,7),r.IsDBNull(8) ? null : L(r,8),S(r,9)));
    }

    public (long ResolvedSupplierId, string ResolvedSupplierName, bool IsReturnSupplier, long UnitCostVnd) QuoteSupplierProductCost(long? supplierId, long productId)
    {
        if (productId <= 0) return (0, "", false, 0);
        using var c = Open();
        var resolvedSup = supplierId is > 0
            ? supplierId.Value
            : N(c, null, @"SELECT COALESCE(
                (SELECT s.id FROM suppliers s
                 LEFT JOIN supplier_groups sg ON sg.id=s.group_id
                 JOIN v7_supplier_group_prices gp ON gp.supplier_group_id=s.group_id
                 WHERE gp.product_id=$id AND s.deleted_at IS NULL AND gp.deleted_at IS NULL
                   AND UPPER(COALESCE(sg.code,''))<>'HOANTRA'
                   AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%'
                   AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%'
                 ORDER BY gp.effective_from DESC,s.id LIMIT 1),
                (SELECT s.id FROM suppliers s LEFT JOIN supplier_groups sg ON sg.id=s.group_id
                 WHERE s.deleted_at IS NULL
                   AND UPPER(COALESCE(sg.code,''))<>'HOANTRA'
                   AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%'
                   AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%'
                 ORDER BY s.id LIMIT 1),
                0)", ("$id", productId));
        var supName = resolvedSup > 0
            ? (Query(c, "SELECT name FROM suppliers WHERE id=$s", r => S(r, 0), ("$s", resolvedSup)).FirstOrDefault() ?? "")
            : "";
        var isReturnSup = resolvedSup > 0 && N(c, null, @"
            SELECT COUNT(*) FROM suppliers s
            LEFT JOIN supplier_groups sg ON sg.id=s.group_id
            WHERE s.id=$sup
              AND (UPPER(COALESCE(sg.code,''))='HOANTRA'
                   OR LOWER(COALESCE(s.name,'')) LIKE '%hoàn trả%'
                   OR LOWER(COALESCE(sg.name,'')) LIKE '%hoàn trả%')",
            ("$sup", resolvedSup)) > 0;
        var cost = isReturnSup ? 0 : N(c, null, @"SELECT COALESCE(
            NULLIF((SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp
                    JOIN suppliers s ON s.group_id=gp.supplier_group_id
                    WHERE s.id=$sup AND gp.product_id=$id AND gp.deleted_at IS NULL AND gp.effective_from<=date('now')
                    ORDER BY gp.effective_from DESC,gp.id DESC LIMIT 1), 0),
            NULLIF((SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp
                    WHERE gp.product_id=$id AND gp.deleted_at IS NULL AND gp.effective_from<=date('now')
                    ORDER BY gp.effective_from DESC,gp.id DESC LIMIT 1), 0),
            NULLIF((SELECT base_cost_vnd FROM products WHERE id=$id), 0),
            0)", ("$sup", resolvedSup), ("$id", productId));
        return (resolvedSup, supName, isReturnSup, cost);
    }

    public int Receive(long productId, long warehouseId, string multiline, long? supplierId = null, int quantityIfNoImei = 0, long? unitCostOverride = null)
    {
        var codes = (multiline ?? "").Replace("\r","").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
           .Where(x => !string.IsNullOrWhiteSpace(x))
           .Distinct(StringComparer.OrdinalIgnoreCase)
           .ToList();
        if (codes.Count == 0 && quantityIfNoImei > 0 && quantityIfNoImei <= 500)
        {
            var stamp = DateTime.Now.ToString("yyMMddHHmmss");
            for (int i = 1; i <= quantityIfNoImei; i++)
                codes.Add($"KHO-{productId}-{stamp}-{i:D3}");
        }
        if (codes.Count == 0 || codes.Count > 500 || codes.Any(x => x.Length > 64))
            throw new InvalidOperationException("Nhập 1–500 IMEI (hoặc nhập Số lượng nhập 1–500), tối đa 64 ký tự / dòng.");
        return Tx((c,t) => {
            var frozenCountNo = QueryTx(c, t, @"SELECT count_no FROM quantity_counts
                WHERE warehouse_id=$w AND status='DRAFT' AND COALESCE(freeze_warehouse,0)=1 AND deleted_at IS NULL
                ORDER BY id DESC LIMIT 1", r => S(r, 0), ("$w", warehouseId)).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(frozenCountNo))
                throw new InvalidOperationException($"Kho này đang tạm khóa xuất-nhập để thực hiện phiên kiểm kê {frozenCountNo}. Vui lòng hoàn tất duyệt hoặc mở khóa phiên kiểm kê trước khi nhập kho.");
            if (N(c,t,"SELECT COUNT(*) FROM products WHERE id=$id AND is_serialized=1 AND is_active=1 AND deleted_at IS NULL",("$id",productId)) == 0)
                throw new InvalidOperationException("Nhập kho theo IMEI chỉ hỗ trợ sản phẩm có serial đang kinh doanh.");
            var resolvedSup = supplierId.HasValue && supplierId.Value > 0
                ? supplierId.Value
                : N(c,t,@"SELECT COALESCE(
                    (SELECT s.id FROM suppliers s
                     LEFT JOIN supplier_groups sg ON sg.id=s.group_id
                     JOIN v7_supplier_group_prices gp ON gp.supplier_group_id=s.group_id
                     WHERE gp.product_id=$id AND s.deleted_at IS NULL AND gp.deleted_at IS NULL
                       AND UPPER(COALESCE(sg.code,''))<>'HOANTRA'
                       AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%'
                       AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%'
                     ORDER BY gp.effective_from DESC,s.id LIMIT 1),
                    (SELECT s.id FROM suppliers s LEFT JOIN supplier_groups sg ON sg.id=s.group_id
                     WHERE s.deleted_at IS NULL
                       AND UPPER(COALESCE(sg.code,''))<>'HOANTRA'
                       AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%'
                       AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%'
                     ORDER BY s.id LIMIT 1),
                    0)",("$id",productId));
            var isReturnSup = resolvedSup > 0 && N(c,t,@"
                SELECT COUNT(*) FROM suppliers s
                LEFT JOIN supplier_groups sg ON sg.id=s.group_id
                WHERE s.id=$sup
                  AND (UPPER(COALESCE(sg.code,''))='HOANTRA'
                       OR LOWER(COALESCE(s.name,'')) LIKE '%hoàn trả%'
                       OR LOWER(COALESCE(sg.name,'')) LIKE '%hoàn trả%')",
                ("$sup", resolvedSup)) > 0;
            var cost = isReturnSup
                ? 0
                : (unitCostOverride is >= 0
                    ? unitCostOverride.Value
                    : N(c,t,@"SELECT COALESCE(
                NULLIF((SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp
                        JOIN suppliers s ON s.group_id=gp.supplier_group_id
                        WHERE s.id=$sup AND gp.product_id=$id AND gp.deleted_at IS NULL AND gp.effective_from<=date('now')
                        ORDER BY gp.effective_from DESC,gp.id DESC LIMIT 1), 0),
                NULLIF((SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp
                        WHERE gp.product_id=$id AND gp.deleted_at IS NULL AND gp.effective_from<=date('now')
                        ORDER BY gp.effective_from DESC,gp.id DESC LIMIT 1), 0),
                NULLIF((SELECT base_cost_vnd FROM products WHERE id=$id), 0),
                0)",("$sup",resolvedSup),("$id",productId)));
            var prodName = QueryTx(c,t,"SELECT sku||' · '||name FROM products WHERE id=$id", r => S(r,0), ("$id",productId)).FirstOrDefault() ?? $"SP #{productId}";
            var code = "NK-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
            Exec(c,t,"INSERT INTO inventory_transactions(code,movement_type,warehouse_id,actor_user_id,notes) VALUES($n,'RECEIVE',$w,$actor,$note)",
              ("$n",code),("$w",warehouseId),("$actor",ActorId),("$note", isReturnSup ? "Nhập kho thiết bị hoàn trả - đã kích hoạt (Không tính công nợ)" : "Nhập kho IMEI"));
            var transId = N(c,t,"SELECT last_insert_rowid()");
            int importedCount = 0;
            long? retroSaleOutTxId = null;
            var skippedInstalled = new List<string>();
            foreach(var rawImei in codes)
            {
                var imei = rawImei.Trim();
                var existing = QueryTx(c,t,@"SELECT id, status, CASE WHEN deleted_at IS NULL THEN 0 ELSE 1 END, COALESCE(customer_id, 0)
                    FROM stock_units WHERE LOWER(TRIM(imei))=LOWER($i) ORDER BY id DESC LIMIT 1",
                    r => (Id: L(r,0), Status: S(r,1), IsDeleted: L(r,2) == 1, CustId: L(r,3)), ("$i", imei)).FirstOrDefault();

                long stockId;
                if (existing.Id > 0)
                {
                    var alreadyReceived = N(c,t,@"SELECT COUNT(*) FROM inventory_transaction_lines tl
                        JOIN inventory_transactions tx ON tx.id=tl.transaction_id
                        WHERE tl.stock_unit_id=$sid AND tl.deleted_at IS NULL AND tx.deleted_at IS NULL AND tx.movement_type='RECEIVE'",
                        ("$sid", existing.Id)) > 0;

                    if (!existing.IsDeleted && existing.Status is "INSTALLED" or "CONSIGNED" or "TECHNICIAN")
                    {
                        var hasActiveAct = N(c,t,"SELECT COUNT(*) FROM activations WHERE stock_unit_id=$sid AND deleted_at IS NULL", ("$sid", existing.Id)) > 0;
                        if (hasActiveAct)
                        {
                            var hasLockedOrPaidPartnerOrderPur = N(c,t,@"SELECT COUNT(*)
                                FROM invoices i
                                WHERE i.invoice_type IN ('PURCHASE','SUPPLIER')
                                  AND i.deleted_at IS NULL
                                  AND i.status <> 'VOID'
                                  AND (
                                      COALESCE(i.is_locked, 0) = 1
                                      OR COALESCE(i.offset_vnd, 0) > 0
                                      OR EXISTS (SELECT 1 FROM payment_allocations pa WHERE pa.invoice_id = i.id AND pa.deleted_at IS NULL)
                                  )
                                  AND i.v7_order_id IN (
                                      SELECT v7_order_id FROM activations WHERE stock_unit_id=$sid AND deleted_at IS NULL AND v7_order_id IS NOT NULL
                                      UNION
                                      SELECT order_id FROM v7_order_lines WHERE stock_unit_id=$sid AND deleted_at IS NULL
                                  )", ("$sid", existing.Id)) > 0;
                            if (alreadyReceived || hasLockedOrPaidPartnerOrderPur || isReturnSup)
                            {
                                skippedInstalled.Add(imei);
                                continue;
                            }

                            // CSKH đã hoàn thành đơn & kích hoạt BSX + IMEI trước khi Kế toán kịp nhập lô IMEI này vào Kho:
                            // Ghi nhận đủ phiếu nhập RECEIVE + công nợ NCC cho Kế toán, đồng thời tự khớp bút toán xuất SALE_OUT (giữ nguyên xe đang ACTIVE)
                            Exec(c,t,@"UPDATE stock_units
                                SET product_id=$p, imei=$i, supplier_id=$sup, updated_at=strftime('%Y-%m-%dT%H:%M:%fZ','now')
                                WHERE id=$id",
                                ("$p",productId),("$i",imei),("$sup",resolvedSup > 0 ? resolvedSup : null),("$id",existing.Id));
                            Exec(c,t,"UPDATE activations SET product_id=$p WHERE stock_unit_id=$id AND deleted_at IS NULL",
                                ("$p",productId),("$id",existing.Id));
                            stockId = existing.Id;

                            Exec(c,t,"INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd) VALUES($t,$s,$p,$cost)",
                                ("$t",transId),("$s",stockId),("$p",productId),("$cost",cost));

                            var hasSaleOut = N(c,t,@"SELECT COUNT(*) FROM inventory_transaction_lines tl
                                JOIN inventory_transactions tx ON tx.id=tl.transaction_id
                                WHERE tl.stock_unit_id=$sid AND tl.deleted_at IS NULL AND tx.deleted_at IS NULL AND tx.movement_type='SALE_OUT'",
                                ("$sid", stockId)) > 0;
                            if (!hasSaleOut)
                            {
                                if (!retroSaleOutTxId.HasValue)
                                {
                                    var outCode = "XK-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
                                    Exec(c,t,"INSERT INTO inventory_transactions(code,movement_type,warehouse_id,customer_id,actor_user_id,notes) VALUES($c,'SALE_OUT',$w,$cust,$actor,'Xuất khớp tự động đơn CSKH đã lắp trước khi nhập lô')",
                                        ("$c",outCode),("$w",warehouseId),("$cust",existing.CustId > 0 ? existing.CustId : null),("$actor",ActorId));
                                    retroSaleOutTxId = N(c,t,"SELECT last_insert_rowid()");
                                }
                                Exec(c,t,"INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd) VALUES($t,$s,$p,$cost)",
                                    ("$t",retroSaleOutTxId.Value),("$s",stockId),("$p",productId),("$cost",cost));
                            }

                            using (AuditRuntime.AllowCompletedOrderSync())
                            {
                                var linkedOrdId = N(c,t,@"SELECT COALESCE(
                                    (SELECT v7_order_id FROM activations WHERE stock_unit_id=$sid AND deleted_at IS NULL AND v7_order_id IS NOT NULL LIMIT 1),
                                    (SELECT order_id FROM v7_order_lines WHERE stock_unit_id=$sid AND deleted_at IS NULL LIMIT 1),
                                    0)", ("$sid", stockId));
                                if (linkedOrdId > 0)
                                {
                                    Exec(c,t,"UPDATE v7_order_lines SET product_id=$p, unit_cost_snapshot_vnd=$cost WHERE order_id=$o AND stock_unit_id=$sid AND deleted_at IS NULL",
                                        ("$p",productId),("$cost",cost),("$o",linkedOrdId),("$sid",stockId));
                                    var ordCost = N(c,t,"SELECT COALESCE(SUM(quantity * unit_cost_snapshot_vnd), 0) FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL", ("$o",linkedOrdId));
                                    Exec(c,t,"UPDATE v7_orders SET deduct_stock=1, warehouse_id=COALESCE(warehouse_id,$w), unit_cost_snapshot_vnd=$oc WHERE id=$o",
                                        ("$w",warehouseId),("$oc",ordCost),("$o",linkedOrdId));
                                    var effId = N(c,t,"SELECT COALESCE((SELECT id FROM v7_stock_effects WHERE stock_unit_id=$s LIMIT 1), 0)", ("$s",stockId));
                                    if (effId > 0)
                                        Exec(c,t,"UPDATE v7_stock_effects SET order_id=$o, deleted_at=NULL, deleted_by=NULL WHERE id=$id", ("$o",linkedOrdId),("$id",effId));
                                    else
                                        Exec(c,t,"INSERT INTO v7_stock_effects(order_id,stock_unit_id) VALUES($o,$s)", ("$o",linkedOrdId),("$s",stockId));

                                    // Chốt chống trùng công nợ NCC: Khi đơn đã chuyển sang deduct_stock=1 (nhập vào lô NK- kho nội bộ), tự động thu hồi chứng từ LNCC- lẻ chưa thanh toán trên đơn đó
                                    GroupPriceResolver.SyncPartnerOrderSupplierInvoices(c, t, linkedOrdId, ActorId, IsMainDeveloper(c, t, ActorId));
                                }
                            }

                            importedCount++;
                            continue;
                        }
                    }
                    Exec(c,t,@"UPDATE stock_units
                        SET product_id=$p, imei=$i, status='IN_STOCK', warehouse_id=$w, supplier_id=$sup,
                            customer_id=NULL, employee_id=NULL, deleted_at=NULL,
                            updated_at=strftime('%Y-%m-%dT%H:%M:%fZ','now')
                        WHERE id=$id",
                        ("$p",productId),("$i",imei),("$w",warehouseId),("$sup",resolvedSup > 0 ? resolvedSup : null),("$id",existing.Id));
                    stockId = existing.Id;
                }
                else
                {
                    Exec(c,t,"INSERT INTO stock_units(product_id,imei,status,warehouse_id,supplier_id) VALUES($p,$i,'IN_STOCK',$w,$sup)",
                        ("$p",productId),("$i",imei),("$w",warehouseId),("$sup",resolvedSup > 0 ? resolvedSup : null));
                    stockId = N(c,t,"SELECT last_insert_rowid()");
                }
                Exec(c,t,"INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd) VALUES($t,$s,$p,$cost)",
                    ("$t",transId),("$s",stockId),("$p",productId),("$cost",cost));
                importedCount++;
            }
            if (importedCount == 0 && skippedInstalled.Count > 0)
            {
                throw new InvalidOperationException($"Tất cả {skippedInstalled.Count} mã IMEI đã tồn tại ở trạng thái Đã lắp đặt / Kích hoạt và đã ghi nhận công nợ NCC ({string.Join(", ", skippedInstalled.Take(5))}{(skippedInstalled.Count > 5 ? "..." : "")}).");
            }
            if (!isReturnSup && resolvedSup > 0 && cost * importedCount > 0)
            {
                var invNo = "NK-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                var totalCost = cost * importedCount;
                Exec(c,t,@"INSERT INTO invoices(invoice_no,invoice_type,supplier_id,issued_at,due_at,amount_vnd,notes)
                    VALUES($no,'PURCHASE',$sup,datetime('now','+7 hours'),date('now','+7 hours','+30 days'),$amt,$note)",
                    ("$no",invNo),("$sup",resolvedSup),("$amt",totalCost),("$note",$"Nhập lô {importedCount} IMEI ({code}): {prodName}"));
                var invId = N(c,t,"SELECT last_insert_rowid()");
                Exec(c,t,"INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,$q,$c)",
                    ("$i",invId),("$d",$"Nhập kho IMEI ({code}): {prodName}"),("$p",productId),("$q",importedCount),("$c",cost));
            }
            Log(c,t,"RECEIVE","INVENTORY_TX",transId,$"{importedCount} thiết bị / Product {productId}");
            return importedCount;
        });
    }

    public void MoveStock(long stockId, string mode, long targetId)
    {
        var transitions = new Dictionary<string,(string Required, string Next)>{
            ["CONSIGN_OUT"] = ("IN_STOCK","CONSIGNED"),
            ["CONSIGN_RETURN"] = ("CONSIGNED","IN_STOCK"),
            ["TECH_OUT"] = ("IN_STOCK","TECHNICIAN"),
            ["TECH_RETURN"] = ("TECHNICIAN","IN_STOCK")
        };
        if (!transitions.TryGetValue(mode, out var move)) throw new InvalidOperationException("Nghiệp vụ di chuyển chưa được hỗ trợ.");
        Tx((c,t) => {
            var found = N(c,t,"SELECT COUNT(*) FROM stock_units WHERE id=$id AND status=$status",("$id",stockId),("$status",move.Required));
            if (found != 1) throw new InvalidOperationException("Thiết bị không còn ở trạng thái hợp lệ để chuyển.");
            var curUnitWh = N(c,t,"SELECT COALESCE(warehouse_id,0) FROM stock_units WHERE id=$id",("$id",stockId));
            var checkWh = mode.EndsWith("RETURN") ? targetId : curUnitWh;
            if (checkWh > 0)
            {
                var frozenNo = QueryTx(c, t, @"SELECT count_no FROM quantity_counts
                    WHERE warehouse_id=$w AND status='DRAFT' AND COALESCE(freeze_warehouse,0)=1 AND deleted_at IS NULL
                    ORDER BY id DESC LIMIT 1", r => S(r, 0), ("$w", checkWh)).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(frozenNo))
                    throw new InvalidOperationException($"Kho liên quan đang tạm khóa xuất-nhập để kiểm kê phiên {frozenNo}. Vui lòng hoàn tất duyệt hoặc hủy phiên kiểm kê trước.");
            }
            var prod = N(c,t,"SELECT product_id FROM stock_units WHERE id=$id",("$id",stockId));
            var cost = N(c,t,"SELECT base_cost_vnd FROM products WHERE id=$id",("$id",prod));
            var warehouseId = mode.EndsWith("RETURN") ? targetId : (long?)null;
            var customerId = mode == "CONSIGN_OUT" ? targetId : (long?)null;
            var employeeId = mode == "TECH_OUT" ? targetId : (long?)null;
            if (mode.EndsWith("RETURN") && N(c,t,"SELECT COUNT(*) FROM warehouses WHERE id=$id AND deleted_at IS NULL",("$id",targetId)) == 0)
                throw new InvalidOperationException("Không tìm thấy kho nhận.");
            if (mode == "CONSIGN_OUT" && N(c,t,"SELECT COUNT(*) FROM customers WHERE id=$id AND deleted_at IS NULL",("$id",targetId)) == 0)
                throw new InvalidOperationException("Không tìm thấy khách hàng.");
            if (mode == "TECH_OUT" && N(c,t,"SELECT COUNT(*) FROM employees WHERE id=$id AND deleted_at IS NULL",("$id",targetId)) == 0)
                throw new InvalidOperationException("Không tìm thấy nhân viên.");
            var code = "CK-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
            Exec(c,t,@"INSERT INTO inventory_transactions(code,movement_type,warehouse_id,customer_id,employee_id,actor_user_id,notes)
              VALUES($code,$m,$w,$c,$e,$actor,'Điều chuyển IMEI')",
              ("$code",code),("$m",mode),("$w",warehouseId),("$c",customerId),("$e",employeeId),("$actor",ActorId));
            var movementId = N(c,t,"SELECT last_insert_rowid()");
            Exec(c,t,"INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd) VALUES($t,$s,$p,$cost)",
              ("$t",movementId),("$s",stockId),("$p",prod),("$cost",cost));
            Exec(c,t,"UPDATE stock_units SET status=$st,warehouse_id=$w,customer_id=$c,employee_id=$e,updated_at=datetime('now') WHERE id=$id",
              ("$st",move.Next),("$w",warehouseId),("$c",customerId),("$e",employeeId),("$id",stockId));
            Log(c,t,mode,"STOCK_UNIT",stockId,$"{move.Required} → {move.Next}");
            return 0;
        });
    }

    public static event Action? OnDevicesChanged;
    public static event Action? OnNavCountsChanged;
    public static void NotifyNavCountsChanged() => OnNavCountsChanged?.Invoke();
    public static void NotifyDevicesChanged()
    {
        OnDevicesChanged?.Invoke();
        OnNavCountsChanged?.Invoke();
    }

    public (long AvailableStock, long OpenOrders, int Due10Devices) NavSidebarSummary(long userId = 0)
    {
        var today = DateTime.Today;
        using var c = Open();

        bool restricted = false;
        if (userId > 0)
        {
            var isAdm = N(c, null, @"SELECT COUNT(*) FROM app_users u
                WHERE u.id=$u AND (u.is_owner=1 OR LOWER(u.username)='vanlt_it'
                    OR EXISTS (SELECT 1 FROM user_roles ur JOIN roles r ON r.id=ur.role_id WHERE ur.user_id=u.id AND ur.deleted_at IS NULL AND r.code='ADMIN'))",
                ("$u", userId)) > 0;
            if (!isAdm)
            {
                restricted = N(c, null, "SELECT COUNT(*) FROM user_scope_settings WHERE user_id=$u AND warehouse_mode='SELECTED'", ("$u", userId)) > 0;
            }
        }

        long availStock;
        long openOrders;
        if (restricted)
        {
            const string whScope = "SELECT warehouse_id FROM user_warehouse_scopes WHERE user_id=$u AND deleted_at IS NULL";
            availStock = N(c, null, $@"
                SELECT COALESCE(SUM(
                    CASE
                      WHEN p.is_serialized = 1 THEN
                        (SELECT COUNT(*) FROM stock_units u WHERE u.product_id=p.id AND u.status='IN_STOCK' AND u.deleted_at IS NULL AND u.warehouse_id IN ({whScope}))
                        + COALESCE((SELECT SUM(qm.delta_qty) FROM quantity_movements qm WHERE qm.product_id=p.id AND qm.deleted_at IS NULL AND qm.warehouse_id IN ({whScope})), 0)
                      ELSE
                        COALESCE((SELECT SUM(qm.delta_qty) FROM quantity_movements qm WHERE qm.product_id=p.id AND qm.deleted_at IS NULL AND qm.warehouse_id IN ({whScope})), 0)
                    END
                ), 0)
                FROM products p
                LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
                WHERE p.is_active=1 AND p.deleted_at IS NULL AND COALESCE(m.product_kind,'GOODS')='GOODS'",
                ("$u", userId));

            openOrders = N(c, null, $@"
                SELECT COUNT(*) FROM v7_orders
                WHERE status IN ('PENDING','APPROVED','DISPATCHED','REPORTED')
                  AND deleted_at IS NULL
                  AND (warehouse_id IS NULL OR warehouse_id IN ({whScope}))",
                ("$u", userId));
        }
        else
        {
            availStock = N(c, null, @"
                SELECT COALESCE(SUM(
                    CASE
                      WHEN p.is_serialized = 1 THEN
                        (SELECT COUNT(*) FROM stock_units u WHERE u.product_id=p.id AND u.status='IN_STOCK' AND u.deleted_at IS NULL)
                        + COALESCE((SELECT SUM(qm.delta_qty) FROM quantity_movements qm WHERE qm.product_id=p.id AND qm.deleted_at IS NULL), 0)
                      ELSE
                        COALESCE((SELECT SUM(qm.delta_qty) FROM quantity_movements qm WHERE qm.product_id=p.id AND qm.deleted_at IS NULL), 0)
                    END
                ), 0)
                FROM products p
                LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
                WHERE p.is_active=1 AND p.deleted_at IS NULL AND COALESCE(m.product_kind,'GOODS')='GOODS'");

            openOrders = N(c, null, @"
                SELECT COUNT(*) FROM v7_orders
                WHERE status IN ('PENDING','APPROVED','DISPATCHED','REPORTED')
                  AND deleted_at IS NULL");
        }

        var dates = Query(c, @"SELECT a.expires_at
          FROM activations a
          JOIN stock_units u ON u.id=a.stock_unit_id
          JOIN products p ON p.id=a.product_id
          JOIN customers c ON c.id=a.customer_id
          WHERE a.deleted_at IS NULL AND COALESCE(a.is_pre_declared,0)=0 AND COALESCE(a.is_renewal_cancelled,0)=0 AND COALESCE(a.status,'ACTIVE')='ACTIVE'",
          r => S(r, 0));
        var due10 = 0;
        foreach (var exp in dates)
        {
            if (DateTime.TryParse(exp, out var dt))
            {
                var days = (dt.Date - today).Days;
                if (days >= 0 && days <= 10)
                    due10++;
            }
        }

        return (Math.Max(0, availStock), Math.Max(0, openOrders), due10);
    }

    public int Due10DevicesCount()
    {
        var today = DateTime.Today;
        using var c = Open();
        var dates = Query(c, @"SELECT a.expires_at
          FROM activations a
          JOIN stock_units u ON u.id=a.stock_unit_id
          JOIN products p ON p.id=a.product_id
          JOIN customers c ON c.id=a.customer_id
          WHERE a.deleted_at IS NULL AND COALESCE(a.is_pre_declared,0)=0 AND COALESCE(a.is_renewal_cancelled,0)=0 AND COALESCE(a.status,'ACTIVE')='ACTIVE'",
          r => S(r, 0));
        var count = 0;
        foreach (var exp in dates)
        {
            if (DateTime.TryParse(exp, out var dt))
            {
                var days = (dt.Date - today).Days;
                if (days >= 0 && days <= 10)
                    count++;
            }
        }
        return count;
    }

    public List<DeviceVm> Devices()
    {
        using var c = Open();
        var priceCache = new Dictionary<(long CustId, long ProdId), long>();
        long LookupRenewal(long custId, long prodId)
        {
            var key = (custId, prodId);
            if (!priceCache.TryGetValue(key, out var val))
            {
                val = GroupPriceResolver.ResolveRenewalPrice(c, null, custId, prodId);
                priceCache[key] = val;
            }
            return val;
        }

        var rawRows = Query(c, @"SELECT a.id,u.imei,p.sku,c.name,a.plate_no,a.activated_at,a.expires_at,c.id,p.id,
          COALESCE(a.vin_no,''),COALESCE(o.code,''),COALESCE(o.contact_name,''),
          COALESCE(a.seller_id, o.seller_record_id, c.seller_id),
          COALESCE(sl.code||' — '||sl.full_name, NULLIF(o.sale_source,''), NULLIF(c.source_name,''), ''),
          COALESCE(NULLIF(a.device_type_label,''),
            CASE WHEN p.sku='SP000001' THEN 'XANHGPS'
                 WHEN p.sku IN ('DX00002','SP000019') THEN 'NASAGPS'
                 WHEN p.sku='SP000005' THEN 'TDCGPS'
                 WHEN p.sku='SP000012' THEN 'AICAM'
                 WHEN p.sku='SP000006' THEN 'mGPS'
                 ELSE p.sku END),
          COALESCE(NULLIF(a.agency_name,''), c.name),
          COALESCE(NULLIF(a.owner_name,''), o.contact_name, ''),
          COALESCE(a.owner_phone,''),
          COALESCE(a.status,'ACTIVE'),
          COALESCE(NULLIF(a.last_renewed_at,''), (SELECT MAX(r2.renewed_at) FROM renewals r2 WHERE r2.activation_id=a.id AND r2.deleted_at IS NULL), ''),
          MAX(COALESCE(a.renewal_count,0), (SELECT COUNT(*) FROM renewals r3 WHERE r3.activation_id=a.id AND r3.deleted_at IS NULL)),
          COALESCE(a.is_pre_declared, 0),
          COALESCE((SELECT ro.code FROM renewals r4 JOIN v7_orders ro ON ro.id=r4.v7_order_id WHERE r4.activation_id=a.id AND r4.deleted_at IS NULL AND ro.deleted_at IS NULL ORDER BY r4.id DESC LIMIT 1), ''),
          a.v7_order_id,
          COALESCE(NULLIF(a.notes,''), o.notes, ''),
          COALESCE(a.is_renewal_cancelled, 0),
          a.cancel_reason_id,
          CASE WHEN COALESCE(a.is_renewal_cancelled, 0) = 1 THEN COALESCE(a.cancel_reason, '') ELSE '' END,
          CASE WHEN COALESCE(a.is_renewal_cancelled, 0) = 1 THEN COALESCE(a.cancelled_renewal_at, '') ELSE '' END,
          CASE
            WHEN COALESCE(a.is_renewal_cancelled, 0) = 1 THEN
              CASE
                WHEN cbu.id IS NULL OR LOWER(COALESCE(cbu.username,''))='vanlt_it' THEN 'Hệ thống / Quản trị'
                ELSE COALESCE(NULLIF(TRIM(cbu.display_name),''), cbu.username)
              END
            ELSE ''
          END
          FROM activations a JOIN stock_units u ON u.id=a.stock_unit_id
          JOIN products p ON p.id=a.product_id
          JOIN customers c ON c.id=a.customer_id
          LEFT JOIN v7_orders o ON o.id=a.v7_order_id AND o.deleted_at IS NULL
          LEFT JOIN v7_sellers sl ON sl.id=COALESCE(a.seller_id, o.seller_record_id, c.seller_id)
          LEFT JOIN app_users cbu ON cbu.id=a.cancelled_renewal_by
          WHERE a.deleted_at IS NULL
          ORDER BY CASE WHEN COALESCE(a.is_pre_declared,0)=1 THEN 0 ELSE 1 END, a.expires_at",
          r => (
              ActId: L(r,0), Imei: S(r,1), Sku: S(r,2), CustName: S(r,3), Plate: S(r,4),
              ActAt: S(r,5), ExpAt: S(r,6), CustId: L(r,7), ProdId: L(r,8),
              Vin: S(r,9), OrdCode: S(r,10), Contact: S(r,11),
              SellerId: r.IsDBNull(12) ? (long?)null : L(r,12), SellerName: S(r,13),
              DevLabel: S(r,14), Agency: S(r,15), Owner: S(r,16), Phone: S(r,17),
              Status: S(r,18), LastRen: S(r,19), RenCnt: L(r,20),
              PreDec: L(r,21) == 1, LastRenOrd: S(r,22), OrdId: r.IsDBNull(23) ? (long?)null : L(r,23),
              Notes: S(r,24),
              RenCancelled: L(r,25) == 1,
              CancelReasonId: r.IsDBNull(26) ? (long?)null : L(r,26),
              CancelReason: S(r,27),
              CancelledAt: S(r,28),
              CancelledBy: S(r,29)));

        var result = new List<DeviceVm>(rawRows.Count);
        foreach (var x in rawRows)
        {
            result.Add(new DeviceVm(
                x.ActId, x.Imei, x.Sku, x.CustName, x.Plate, x.ActAt, x.ExpAt, x.CustId, x.ProdId,
                x.Vin, x.OrdCode, x.Contact, x.SellerId, x.SellerName,
                x.DevLabel, x.Agency, x.Owner, x.Phone, x.Status, x.LastRen, x.RenCnt,
                LookupRenewal(x.CustId, x.ProdId), x.PreDec, x.LastRenOrd, x.OrdId, x.Notes,
                x.RenCancelled, x.CancelReasonId, x.RenCancelled ? x.CancelReason : "",
                x.RenCancelled ? x.CancelledAt : "", x.RenCancelled ? x.CancelledBy : ""));
        }
        return result;
    }

    private bool CanTransferDeviceMethod1(SqliteConnection c, SqliteTransaction? tx, long actorId)
    {
        if (actorId <= 0) return false;
        return N(c, tx, @"SELECT COUNT(*) FROM app_users u
            WHERE u.id=$u AND u.is_active=1 AND (
                u.is_owner=1
                OR LOWER(u.username)='vanlt_it'
                OR EXISTS (
                    SELECT 1 FROM user_roles ur JOIN roles r ON r.id=ur.role_id
                    WHERE ur.user_id=u.id AND ur.deleted_at IS NULL
                      AND UPPER(r.code) IN ('OWNER','ADMIN','MANAGER','ACCOUNTANT','CSKH','SELLER')
                )
            )", ("$u", actorId)) > 0;
    }

    private bool CanTransferDeviceOnRenew(SqliteConnection c, SqliteTransaction? tx, long actorId)
    {
        if (actorId <= 0) return false;
        return N(c, tx, @"SELECT COUNT(*) FROM app_users u
            WHERE u.id=$u AND u.is_active=1 AND (
                u.is_owner=1
                OR LOWER(u.username)='vanlt_it'
                OR EXISTS (
                    SELECT 1 FROM user_roles ur JOIN roles r ON r.id=ur.role_id
                    WHERE ur.user_id=u.id AND ur.deleted_at IS NULL
                      AND UPPER(r.code) IN ('OWNER','ADMIN','MANAGER','ACCOUNTANT','CSKH','SELLER')
                )
            )", ("$u", actorId)) > 0;
    }

    public (long StandardPriceVnd, long InstalledPriceVnd, long RenewalPriceVnd) PreviewCustomerGroupPrices(long customerId, long productId)
    {
        if (customerId <= 0 || productId <= 0) return (0, 0, 0);
        using var c = Open();
        var std = GroupPriceResolver.ResolveOrderPrice(c, null, customerId, productId, "STANDARD").FinalPriceVnd;
        var inst = GroupPriceResolver.ResolveOrderPrice(c, null, customerId, productId, "INSTALLED").FinalPriceVnd;
        var ren = GroupPriceResolver.ResolveRenewalPrice(c, null, customerId, productId);
        return (std, inst, ren);
    }

    public bool CanTransferDeviceMethod1User(long userId)
    {
        if (userId <= 0) return false;
        using var c = Open();
        return CanTransferDeviceMethod1(c, null, userId);
    }

    public bool CanTransferDeviceOnRenewUser(long userId)
    {
        if (userId <= 0) return false;
        using var c = Open();
        return CanTransferDeviceOnRenew(c, null, userId);
    }

    private static bool HasSinglePermissionGrantDb(SqliteConnection c, SqliteTransaction? t, long userId, string permKey)
    {
        var ovr = QueryAny(c, t, "SELECT COALESCE((SELECT effect FROM user_permission_overrides WHERE user_id=$u AND permission_key=$k AND deleted_at IS NULL LIMIT 1), '')",
            r => S(r, 0), ("$u", userId), ("$k", permKey)).FirstOrDefault() ?? "";
        if (ovr == "DENY") return false;
        if (ovr == "ALLOW") return true;
        return N(c, t, @"SELECT COUNT(*) FROM role_permissions rp
            JOIN user_roles ur ON ur.role_id = rp.role_id
            WHERE ur.user_id = $u AND ur.deleted_at IS NULL AND rp.deleted_at IS NULL AND rp.permission_key = $k",
            ("$u", userId), ("$k", permKey)) > 0;
    }

    private static bool CanAdjustCompletedOrder(SqliteConnection c, SqliteTransaction? t, long userId)
    {
        if (userId <= 0) return false;
        if (N(c, t, "SELECT COUNT(*) FROM app_users WHERE id=$u AND is_active=1 AND deleted_at IS NULL", ("$u", userId)) == 0)
            return false;
        var isAdminOrOwner = N(c, t, @"SELECT COUNT(*) FROM app_users u
            WHERE u.id=$u AND u.is_active=1 AND (
                u.is_owner=1
                OR LOWER(u.username)='vanlt_it'
                OR EXISTS (SELECT 1 FROM user_roles ur JOIN roles r ON r.id=ur.role_id WHERE ur.user_id=u.id AND ur.deleted_at IS NULL AND r.code='ADMIN')
            )", ("$u", userId)) > 0;
        if (isAdminOrOwner) return true;
        if (N(c, t, "SELECT COUNT(*) FROM user_scope_settings WHERE user_id=$u AND warehouse_mode='SELECTED'", ("$u", userId)) > 0)
            return false;
        return HasSinglePermissionGrantDb(c, t, userId, TNM.Management.Security.Permissions.OrdersView)
            && HasSinglePermissionGrantDb(c, t, userId, TNM.Management.Security.Permissions.OrdersAdjustCompleted);
    }

    public bool CanAdjustCompletedOrderUser(long userId)
    {
        if (userId <= 0) return false;
        using var c = Open();
        return CanAdjustCompletedOrder(c, null, userId);
    }

    private static bool CanCancelFinancePayment(SqliteConnection c, SqliteTransaction? t, long userId)
    {
        if (userId <= 0) return false;
        if (N(c, t, "SELECT COUNT(*) FROM app_users WHERE id=$u AND is_active=1 AND deleted_at IS NULL", ("$u", userId)) == 0)
            return false;
        var isAdminOrOwner = N(c, t, @"SELECT COUNT(*) FROM app_users u
            WHERE u.id=$u AND u.is_active=1 AND (
                u.is_owner=1
                OR LOWER(u.username)='vanlt_it'
                OR EXISTS (SELECT 1 FROM user_roles ur JOIN roles r ON r.id=ur.role_id WHERE ur.user_id=u.id AND ur.deleted_at IS NULL AND r.code='ADMIN')
            )", ("$u", userId)) > 0;
        if (isAdminOrOwner) return true;
        return HasSinglePermissionGrantDb(c, t, userId, TNM.Management.Security.Permissions.FinanceView)
            && HasSinglePermissionGrantDb(c, t, userId, TNM.Management.Security.Permissions.FinancePaymentCancel);
    }

    public bool CanCancelFinancePaymentUser(long userId)
    {
        if (userId <= 0) return false;
        using var c = Open();
        return CanCancelFinancePayment(c, null, userId);
    }

    public string UpdateDeviceActivation(
        long activationId,
        string activatedAt,
        int durationMonths = 12,
        string? plateNo = null,
        string? vinNo = null,
        string? customExpiresAt = null,
        long? sellerId = null,
        string? status = null,
        string? ownerName = null,
        string? ownerPhone = null,
        long? newCustomerId = null,
        long actorId = 0,
        bool syncUnpaidOrdersAndInvoices = true,
        string? notes = null)
    {
        string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"];
        if (!DateTime.TryParseExact((activatedAt ?? "").Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var actDate))
            throw new InvalidOperationException("Ngày kích hoạt không hợp lệ (định dạng dd/MM/yyyy hoặc yyyy-MM-dd).");
        var months = durationMonths > 0 ? durationMonths : 12;
        var expDate = actDate.AddMonths(months);
        if (!string.IsNullOrWhiteSpace(customExpiresAt))
        {
            if (!DateTime.TryParseExact(customExpiresAt.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out expDate))
                throw new InvalidOperationException("Ngày hết hạn (Hạn gia hạn) không hợp lệ (định dạng dd/MM/yyyy hoặc yyyy-MM-dd).");
        }

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        if (effActor > 0) ActorId = effActor;
        using var scope = effActor > 0 ? AuditRuntime.As(effActor) : null;
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();
        try
        {
            var summaryMessage = Tx((c, t) =>
            {
                var isMain = IsMainDeveloper(c, t, effActor);
                var cur = QueryTx(c, t, @"SELECT a.id, a.stock_unit_id, a.customer_id, COALESCE(c.name,''), a.product_id, p.sku, p.name,
                        COALESCE(a.v7_order_id,0), COALESCE(a.expires_at,''), u.imei, COALESCE(a.plate_no,''),
                        COALESCE(NULLIF(a.device_type_label,''),
                            CASE WHEN p.sku='SP000001' THEN 'XANHGPS'
                                 WHEN p.sku IN ('DX00002','SP000019') THEN 'NASAGPS'
                                 WHEN p.sku='SP000005' THEN 'TDCGPS'
                                 WHEN p.sku='SP000012' THEN 'AICAM'
                                 WHEN p.sku='SP000006' THEN 'mGPS'
                                 ELSE p.sku END),
                        COALESCE(a.activated_at,''), COALESCE(a.vin_no,''), COALESCE(a.owner_name,''),
                        COALESCE(a.owner_phone,''), COALESCE(a.status,'ACTIVE'), COALESCE(a.seller_id,0),
                        COALESCE(sl.code||' — '||sl.full_name, ''), COALESCE(a.is_pre_declared,0), COALESCE(a.notes,'')
                    FROM activations a
                    JOIN stock_units u ON u.id=a.stock_unit_id
                    JOIN products p ON p.id=a.product_id
                    LEFT JOIN customers c ON c.id=a.customer_id
                    LEFT JOIN v7_sellers sl ON sl.id=a.seller_id
                    WHERE a.id=$id AND a.deleted_at IS NULL",
                    r => (Id: L(r, 0), StockUnitId: L(r, 1), CustId: L(r, 2), CustName: S(r, 3),
                          ProdId: L(r, 4), ProdSku: S(r, 5), ProdName: S(r, 6), OrderId: L(r, 7),
                          ExpiresAt: S(r, 8), Imei: S(r, 9), OldPlate: S(r, 10), DevLabel: S(r, 11),
                          OldActAt: S(r, 12), OldVin: S(r, 13), OldOwner: S(r, 14),
                          OldPhone: S(r, 15), OldStatus: S(r, 16), OldSellerId: L(r, 17),
                          OldSellerLabel: S(r, 18), IsPreDeclared: L(r, 19) == 1, OldNotes: S(r, 20)),
                    ("$id", activationId)).SingleOrDefault();

                if (cur.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy thiết bị kích hoạt.");

                var targetCustId = newCustomerId is > 0 ? newCustomerId.Value : cur.CustId;
                var isTransferring = targetCustId != cur.CustId;

                if (isTransferring && !CanTransferDeviceMethod1(c, t, effActor))
                    throw new InvalidOperationException("Tài khoản hiện tại không có quyền chuyển đổi Đại lý / HTX / Khách lẻ (chỉ dành cho CSKH, Kế toán, Quản lý, Admin, Owner).");

                var targetCust = (Id: cur.CustId, Name: cur.CustName, SellerId: cur.OldSellerId, SellerLabel: cur.OldSellerLabel);
                if (isTransferring)
                {
                    targetCust = QueryTx(c, t, @"SELECT cu.id, cu.name, COALESCE(cu.seller_id, 0), COALESCE(sl.code||' — '||sl.full_name, NULLIF(cu.source_name,''), '')
                        FROM customers cu
                        LEFT JOIN v7_sellers sl ON sl.id=cu.seller_id AND sl.deleted_at IS NULL
                        WHERE cu.id=$id AND cu.deleted_at IS NULL",
                        r => (Id: L(r, 0), Name: S(r, 1), SellerId: L(r, 2), SellerLabel: S(r, 3)), ("$id", targetCustId)).SingleOrDefault();
                    if (targetCust.Id == 0)
                        throw new InvalidOperationException("Không tìm thấy Đại lý / HTX / Khách lẻ mới đã chọn.");
                }

                var actStr = cur.IsPreDeclared ? cur.OldActAt : actDate.ToString("yyyy-MM-dd");
                var expStr = cur.IsPreDeclared ? cur.ExpiresAt : expDate.ToString("yyyy-MM-dd");

                string? normStatus = null;
                if (!cur.IsPreDeclared && !string.IsNullOrWhiteSpace(status))
                {
                    normStatus = status.Trim().ToUpperInvariant() is "DISABLED" or "LOCKED" or "KHOÁ" or "KHÓA" ? "DISABLED" : "ACTIVE";
                }

                var effPlate = plateNo is not null ? plateNo.Trim() : cur.OldPlate;
                var effVin = vinNo is not null ? vinNo.Trim() : cur.OldVin;
                var effOwner = ownerName is not null ? ownerName.Trim() : cur.OldOwner;
                var effPhone = ownerPhone is not null ? ownerPhone.Trim() : cur.OldPhone;
                var effNotes = notes is not null ? notes.Trim() : cur.OldNotes;
                var effStatus = normStatus ?? cur.OldStatus;
                long? resolvedSellerId = isTransferring
                    ? (sellerId is > 0 ? sellerId.Value : (targetCust.SellerId > 0 ? targetCust.SellerId : null))
                    : (sellerId is > 0 ? sellerId.Value : null);

                var oldStdPrice = GroupPriceResolver.ResolveOrderPrice(c, t, cur.CustId, cur.ProdId, "STANDARD").FinalPriceVnd;
                var oldInstPrice = GroupPriceResolver.ResolveOrderPrice(c, t, cur.CustId, cur.ProdId, "INSTALLED").FinalPriceVnd;
                var oldRenPrice = GroupPriceResolver.ResolveRenewalPrice(c, t, cur.CustId, cur.ProdId);

                Exec(c, t, @"UPDATE activations SET
                    customer_id=$cust,
                    agency_name=CASE WHEN $tr=1 THEN $agency ELSE agency_name END,
                    seller_id=CASE WHEN $tr=1 THEN $seller ELSE COALESCE($seller, seller_id) END,
                    activated_at=$act,
                    expires_at=$exp,
                    plate_no=COALESCE($plate, plate_no),
                    vin_no=COALESCE($vin, vin_no),
                    status=COALESCE($st, status),
                    owner_name=COALESCE($owner, owner_name),
                    owner_phone=COALESCE($phone, owner_phone),
                    notes=COALESCE($notes, notes),
                    updated_at=datetime('now'),
                    updated_by=$actor
                    WHERE id=$id",
                    ("$cust", targetCust.Id),
                    ("$tr", isTransferring ? 1 : 0),
                    ("$agency", targetCust.Name),
                    ("$seller", resolvedSellerId),
                    ("$act", actStr),
                    ("$exp", expStr),
                    ("$plate", plateNo is not null ? effPlate : null),
                    ("$vin", vinNo is not null ? effVin : null),
                    ("$st", normStatus),
                    ("$owner", ownerName is not null ? effOwner : null),
                    ("$phone", ownerPhone is not null ? effPhone : null),
                    ("$notes", notes is not null ? effNotes : null),
                    ("$actor", effActor > 0 ? effActor : null),
                    ("$id", activationId));

                if (!cur.IsPreDeclared && expDate.Date >= DateTime.Today)
                {
                    Exec(c, t, @"UPDATE activations
                        SET is_renewal_cancelled=0, cancel_reason_id=NULL, cancel_reason='', cancelled_renewal_at='', cancelled_renewal_by=NULL
                        WHERE id=$id AND COALESCE(is_renewal_cancelled,0)=1", ("$id", activationId));
                }

                // Đồng bộ hạn mới (new_expiry) của đợt gia hạn gần nhất chưa khóa sổ nếu sửa ngày hết hạn
                var latestRenewalId = N(c, t, @"SELECT COALESCE((SELECT r.id FROM renewals r
                    LEFT JOIN invoices i ON i.renewal_id=r.id AND i.deleted_at IS NULL
                    WHERE r.activation_id=$id AND r.deleted_at IS NULL AND r.is_locked=0 AND COALESCE(i.is_locked,0)=0
                    ORDER BY r.renewed_at DESC, r.id DESC LIMIT 1), 0)", ("$id", activationId));
                if (latestRenewalId > 0 && !string.Equals(cur.ExpiresAt, expStr, StringComparison.OrdinalIgnoreCase))
                {
                    Exec(c, t, "UPDATE renewals SET new_expiry=$exp WHERE id=$rid", ("$exp", expStr), ("$rid", latestRenewalId));
                    Exec(c, t, "UPDATE v7_order_lines SET new_expiry=$exp WHERE renewal_id=$rid AND deleted_at IS NULL", ("$exp", expStr), ("$rid", latestRenewalId));
                }

                // Đồng bộ Biển số / Số khung sang các dòng đơn hàng (SO7/TM7/GH7) gắn với thiết bị này nếu nhân viên cập nhật thông tin xe
                if ((plateNo is not null && !string.Equals(cur.OldPlate, effPlate, StringComparison.Ordinal))
                    || (vinNo is not null && !string.Equals(cur.OldVin, effVin, StringComparison.Ordinal)))
                {
                    Exec(c, t, @"UPDATE v7_order_lines
                        SET plate_no=CASE WHEN $hasPlate=1 THEN $plate ELSE plate_no END,
                            vin_no=CASE WHEN $hasVin=1 THEN $vin ELSE vin_no END
                        WHERE (activation_id=$aid OR (stock_unit_id=$sid AND $sid>0)) AND deleted_at IS NULL",
                        ("$hasPlate", plateNo is not null ? 1 : 0), ("$plate", effPlate),
                        ("$hasVin", vinNo is not null ? 1 : 0), ("$vin", effVin),
                        ("$aid", activationId), ("$sid", cur.StockUnitId));
                }

                int syncedRenewalCount = 0;
                int syncedInvoiceCount = 0;
                int preservedHistoryCount = 0;
                long previewNewStdPrice = GroupPriceResolver.ResolveOrderPrice(c, t, targetCust.Id, cur.ProdId, "STANDARD").FinalPriceVnd;
                long previewNewInstPrice = GroupPriceResolver.ResolveOrderPrice(c, t, targetCust.Id, cur.ProdId, "INSTALLED").FinalPriceVnd;
                long previewNewRenewalPrice = GroupPriceResolver.ResolveRenewalPrice(c, t, targetCust.Id, cur.ProdId);
                string resolvedNewSellerLabel = resolvedSellerId.HasValue
                    ? (QueryTx(c, t, "SELECT code||' — '||full_name FROM v7_sellers WHERE id=$id", r => S(r, 0), ("$id", resolvedSellerId.Value)).FirstOrDefault() ?? targetCust.SellerLabel)
                    : "";

                if (isTransferring)
                {
                    Exec(c, t, "UPDATE stock_units SET customer_id=$cust, updated_at=datetime('now') WHERE id=$sid",
                        ("$cust", targetCust.Id), ("$sid", cur.StockUnitId));

                    if (syncUnpaidOrdersAndInvoices)
                    {
                        // A. Đồng bộ các đợt gia hạn (renewals), Đơn gia hạn GH7 & Hóa đơn công nợ RENEWAL chưa thu / chưa khóa sang đơn vị mới theo giá Nhóm KH mới (chuẩn theo số tháng thực tế)
                        var activeRenewals = QueryTx(c, t, @"SELECT r.id, r.renewed_at, r.amount_vnd, r.payment_method, COALESCE(r.seller_name,''), r.is_locked, COALESCE(r.v7_order_id,0),
                                COALESCE(r.duration_months, 12), COALESCE(r.previous_expiry,''), COALESCE(r.new_expiry,'')
                            FROM renewals r
                            WHERE r.activation_id=$id AND r.deleted_at IS NULL AND COALESCE(r.customer_id, $oldCust)=$oldCust
                            ORDER BY r.renewed_at ASC, r.id ASC",
                            r => (Id: L(r, 0), RenAt: S(r, 1), OldAmt: L(r, 2), PayMethod: S(r, 3), SellerName: S(r, 4), Locked: L(r, 5) == 1, RenOrdId: L(r, 6),
                                  DurMonths: (int)L(r, 7), PrevExp: S(r, 8), NewExp: S(r, 9)),
                            ("$id", activationId), ("$oldCust", cur.CustId));

                        foreach (var ren in activeRenewals)
                        {
                            var renInvLockedOrPaid = N(c, t, @"SELECT COUNT(*) FROM invoices i
                                WHERE (i.renewal_id=$r OR ($ro>0 AND i.v7_order_id=$ro)) AND i.invoice_type='RENEWAL' AND i.deleted_at IS NULL AND i.status<>'VOID'
                                  AND (i.is_locked=1 OR EXISTS (SELECT 1 FROM payment_allocations pa WHERE pa.invoice_id=i.id AND pa.deleted_at IS NULL AND pa.allocated_vnd>0))",
                                ("$r", ren.Id), ("$ro", ren.RenOrdId)) > 0;

                            if (!isMain && (ren.Locked || renInvLockedOrPaid))
                            {
                                preservedHistoryCount++;
                                continue;
                            }

                            DateTime? atDt = DateTime.TryParse(ren.RenAt, out var parsedDt) ? parsedDt : null;
                            DateTime? prevDt = DateTime.TryParse(ren.PrevExp, out var ppd) ? ppd.Date : null;
                            DateTime? nextDt = DateTime.TryParse(ren.NewExp, out var pnd) ? pnd.Date : null;
                            var effDurM = ren.DurMonths > 0 ? ren.DurMonths : 12;
                            var nextRenPrice = GroupPriceResolver.ResolveRenewalPriceForDuration(c, t, targetCust.Id, cur.ProdId, effDurM, prevDt, nextDt, atDt);
                            var nextRenCost = GroupPriceResolver.ResolveRenewalCostForDuration(c, t, targetCust.Id, cur.ProdId, effDurM, prevDt, nextDt, atDt);
                            var effRenSellerName = !string.IsNullOrWhiteSpace(resolvedNewSellerLabel) ? resolvedNewSellerLabel : ren.SellerName;

                            Exec(c, t, "UPDATE renewals SET customer_id=$cust, seller_id=COALESCE($seller, seller_id), seller_name=$sname, amount_vnd=$amt WHERE id=$rid",
                                ("$cust", targetCust.Id), ("$seller", resolvedSellerId), ("$sname", effRenSellerName), ("$amt", nextRenPrice), ("$rid", ren.Id));
                            syncedRenewalCount++;

                            var plateSeg = !string.IsNullOrWhiteSpace(effPlate) ? $" · Biển số: {effPlate}" : "";
                            var sellerSeg = !string.IsNullOrWhiteSpace(effRenSellerName) ? $" · NV bán hàng: {effRenSellerName}" : "";
                            var renNote = $"Gia hạn {effDurM} tháng · Thiết bị: {cur.DevLabel} (IMEI: {cur.Imei}{plateSeg}){sellerSeg}";

                            bool isSingleRenOrder = ren.RenOrdId > 0 && N(c, t, "SELECT COUNT(*) FROM renewals WHERE v7_order_id=$ro AND id<>$rid AND deleted_at IS NULL", ("$ro", ren.RenOrdId), ("$rid", ren.Id)) == 0;
                            if (ren.RenOrdId > 0)
                            {
                                if (isSingleRenOrder)
                                {
                                    Exec(c, t, "UPDATE v7_order_lines SET unit_price_vnd=$amt, unit_cost_snapshot_vnd=$cost WHERE order_id=$ro AND deleted_at IS NULL",
                                        ("$amt", nextRenPrice), ("$cost", nextRenCost), ("$ro", ren.RenOrdId));
                                    Exec(c, t, "UPDATE v7_orders SET customer_id=$cust, seller_record_id=$seller, sale_source=$src, unit_price_vnd=$amt, unit_cost_snapshot_vnd=$cost WHERE id=$ro",
                                        ("$cust", targetCust.Id), ("$seller", resolvedSellerId), ("$src", effRenSellerName), ("$amt", nextRenPrice), ("$cost", nextRenCost), ("$ro", ren.RenOrdId));
                                }
                                else
                                {
                                    var nowRenIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                                    Exec(c, t, "UPDATE v7_order_lines SET renewal_id=NULL, activation_id=NULL, stock_unit_id=NULL, deleted_at=$now WHERE order_id=$ro AND (renewal_id=$rid OR activation_id=$aid) AND deleted_at IS NULL",
                                        ("$now", nowRenIso), ("$ro", ren.RenOrdId), ("$rid", ren.Id), ("$aid", cur.Id));
                                    RecalculateV7OrderHeaderFromLines(c, t, ren.RenOrdId);

                                    var groupRenInv = QueryTx(c, t, "SELECT id, amount_vnd, COALESCE(offset_vnd,0), is_locked FROM invoices WHERE v7_order_id=$ro AND invoice_type='RENEWAL' AND deleted_at IS NULL AND status<>'VOID' ORDER BY id DESC LIMIT 1",
                                        r => (Id: L(r, 0), Amt: L(r, 1), Offset: L(r, 2), Locked: L(r, 3) == 1), ("$ro", ren.RenOrdId)).FirstOrDefault();
                                    if (groupRenInv.Id > 0 && (isMain || !groupRenInv.Locked))
                                    {
                                        var remGrpAmt = Math.Max(0, groupRenInv.Amt - ren.OldAmt);
                                        var remGrpPaid = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", groupRenInv.Id));
                                        var remGrpSettled = remGrpPaid + groupRenInv.Offset;
                                        var remGrpSt = remGrpAmt <= 0 ? "VOID" : (remGrpSettled <= 0 ? "OPEN" : (remGrpSettled >= remGrpAmt ? "PAID" : "PARTIAL"));
                                        Exec(c, t, "UPDATE invoices SET amount_vnd=$amt, status=$st WHERE id=$i", ("$amt", remGrpAmt), ("$st", remGrpSt), ("$i", groupRenInv.Id));
                                        var gil = QueryTx(c, t, "SELECT id, quantity FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL ORDER BY id DESC LIMIT 1",
                                            r => (Id: L(r, 0), Qty: L(r, 1)), ("$i", groupRenInv.Id)).FirstOrDefault();
                                        if (gil.Id > 0)
                                        {
                                            if (gil.Qty > 1) Exec(c, t, "UPDATE invoice_lines SET quantity=quantity-1 WHERE id=$id", ("$id", gil.Id));
                                            else Exec(c, t, "UPDATE invoice_lines SET unit_price_vnd=$amt WHERE id=$id", ("$amt", remGrpAmt), ("$id", gil.Id));
                                        }
                                        syncedInvoiceCount++;
                                    }

                                    // Tạo Đơn GH7 riêng đứng tên đơn vị mới cho xe vừa tách khỏi đơn gộp GH7
                                    var renIssuedDay = string.IsNullOrWhiteSpace(ren.RenAt) ? VnDateTimeHelper.TodayVn.ToString("yyyy-MM-dd") : ren.RenAt;
                                    Exec(c, t, @"INSERT INTO v7_orders(code,order_kind,customer_id,seller_id,seller_record_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,source,status,installer,installer_fee_vnd,no_install_fee,contact_name,customer_phone,sale_source,duration_months,deduct_stock,collect_on_delivery,plate_no,imei,notes,activated_at)
                                        VALUES(lower(hex(randomblob(16))),'RENEWAL',$c,$actor,$seller,$p,1,$price,$cost,'INTERNAL','PENDING','Gia hạn dịch vụ',0,1,$owner,$phone,$src,$dur,0,0,$plate,$imei,$notes,$act)",
                                        ("$c", targetCust.Id), ("$actor", effActor > 0 ? effActor : 1), ("$seller", resolvedSellerId), ("$p", cur.ProdId),
                                        ("$price", nextRenPrice), ("$cost", nextRenCost), ("$owner", effOwner), ("$phone", effPhone), ("$src", effRenSellerName),
                                        ("$dur", effDurM), ("$plate", effPlate), ("$imei", StripDelSuffix(cur.Imei)), ("$notes", renNote), ("$act", renIssuedDay));
                                    var splitGhOrdId = N(c, t, "SELECT last_insert_rowid()");
                                    var splitGhOrdCode = $"GH7-{splitGhOrdId:000000}";
                                    Exec(c, t, "UPDATE v7_orders SET code=$code WHERE id=$id", ("$code", splitGhOrdCode), ("$id", splitGhOrdId));
                                    Exec(c, t, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,installer_fee_vnd,imei,plate_no,vin_no,stock_unit_id,activation_id,renewal_id,prev_expiry,new_expiry)
                                        VALUES($o,$p,1,$price,$cost,0,$imei,$plate,$vin,$sid,$aid,$rid,$prev,$next)",
                                        ("$o", splitGhOrdId), ("$p", cur.ProdId), ("$price", nextRenPrice), ("$cost", nextRenCost),
                                        ("$imei", StripDelSuffix(cur.Imei)), ("$plate", effPlate), ("$vin", effVin), ("$sid", cur.StockUnitId),
                                        ("$aid", cur.Id), ("$rid", ren.Id), ("$prev", ren.PrevExp), ("$next", ren.NewExp));
                                    Exec(c, t, "UPDATE v7_orders SET status='COMPLETED', completed_at=CURRENT_TIMESTAMP WHERE id=$id", ("$id", splitGhOrdId));
                                    Exec(c, t, "UPDATE renewals SET v7_order_id=$ro WHERE id=$rid", ("$ro", splitGhOrdId), ("$rid", ren.Id));

                                    if (nextRenPrice > 0)
                                    {
                                        var splitGhNo = "GH-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                                        Exec(c, t, @"INSERT INTO invoices(invoice_no,invoice_type,customer_id,v7_order_id,renewal_id,issued_at,due_at,amount_vnd,notes)
                                            VALUES($no,'RENEWAL',$c,$ro,$r,$renAt,date($renAt,'+30 days'),$amt,$notes)",
                                            ("$no", splitGhNo), ("$c", targetCust.Id), ("$ro", splitGhOrdId), ("$r", ren.Id), ("$renAt", renIssuedDay), ("$amt", nextRenPrice), ("$notes", $"Đơn gia hạn {splitGhOrdCode} · {renNote}"));
                                        var splitGhId = N(c, t, "SELECT last_insert_rowid()");
                                        Exec(c, t, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,1,$u)",
                                            ("$i", splitGhId), ("$d", renNote), ("$p", cur.ProdId), ("$u", nextRenPrice));
                                        syncedInvoiceCount++;
                                    }
                                }
                            }

                            var renInvs = QueryTx(c, t, @"SELECT id, status, COALESCE(offset_vnd,0), is_locked
                                FROM invoices
                                WHERE (renewal_id=$r OR ($singleOrd=1 AND v7_order_id=$ro)) AND invoice_type='RENEWAL' AND deleted_at IS NULL AND status<>'VOID'",
                                r => (Id: L(r, 0), Status: S(r, 1), Offset: L(r, 2), Locked: L(r, 3) == 1),
                                ("$r", ren.Id), ("$singleOrd", isSingleRenOrder ? 1 : 0), ("$ro", ren.RenOrdId));

                            foreach (var inv in renInvs)
                            {
                                if (!isMain && inv.Locked) continue;
                                Exec(c, t, "UPDATE invoice_lines SET description=$desc, unit_price_vnd=$amt WHERE invoice_id=$inv AND deleted_at IS NULL",
                                    ("$desc", renNote), ("$amt", nextRenPrice), ("$inv", inv.Id));

                                var allocs = QueryTx(c, t, "SELECT id, payment_id, allocated_vnd FROM payment_allocations WHERE invoice_id=$inv AND deleted_at IS NULL",
                                    r => (AllocId: L(r, 0), PayId: L(r, 1), Amt: L(r, 2)), ("$inv", inv.Id));
                                foreach (var pid in allocs.Select(a => a.PayId).Distinct())
                                {
                                    Exec(c, t, "UPDATE payments SET customer_id=$cust, payee_name=$payee WHERE id=$p AND deleted_at IS NULL",
                                        ("$cust", targetCust.Id), ("$payee", targetCust.Name), ("$p", pid));
                                }
                                if (isMain && ren.PayMethod == "CASH" && allocs.Count == 1 && inv.Status == "PAID" && nextRenPrice > 0)
                                {
                                    Exec(c, t, "UPDATE payment_allocations SET allocated_vnd=$amt WHERE id=$id", ("$amt", nextRenPrice), ("$id", allocs[0].AllocId));
                                    Exec(c, t, "UPDATE payments SET amount_vnd=$amt WHERE id=$p AND deleted_at IS NULL", ("$amt", nextRenPrice), ("$p", allocs[0].PayId));
                                }
                                var paidSum = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$inv AND deleted_at IS NULL", ("$inv", inv.Id));
                                var settled = paidSum + inv.Offset;
                                var nextInvSt = nextRenPrice <= 0 ? "PAID" : (settled <= 0 ? "OPEN" : (settled >= nextRenPrice ? "PAID" : "PARTIAL"));
                                Exec(c, t, "UPDATE invoices SET customer_id=$cust, amount_vnd=$amt, status=$st, notes=$notes WHERE id=$inv",
                                    ("$cust", targetCust.Id), ("$amt", nextRenPrice), ("$st", nextInvSt), ("$notes", renNote), ("$inv", inv.Id));
                                syncedInvoiceCount++;
                            }
                        }

                        // B. Đồng bộ Đơn hàng lắp đặt / thương mại (SO7 / TM7) & Hóa đơn SALE chưa thu / chưa khóa sang đơn vị mới theo giá Nhóm KH mới (chuẩn theo thời hạn & loại đơn)
                        if (cur.OrderId > 0)
                        {
                            var ord = QueryTx(c, t, @"SELECT id, code, quantity, COALESCE(no_install_fee,0),
                                    COALESCE(NULLIF(substr(completed_at,1,10),''), NULLIF(substr(created_at,1,10),''), date('now')),
                                    COALESCE(duration_months, 12), COALESCE(order_kind, 'INSTALL'), COALESCE(source, 'INTERNAL'),
                                    warehouse_id, COALESCE(installer, ''), installer_employee_id, COALESCE(deduct_stock, 1)
                                FROM v7_orders WHERE id=$o AND customer_id=$oldCust AND deleted_at IS NULL AND status<>'CANCELLED'",
                                r => (Id: L(r, 0), Code: S(r, 1), Qty: L(r, 2), NoInst: L(r, 3) == 1, OrdDate: S(r, 4),
                                      DurMonths: L(r, 5) > 0 ? L(r, 5) : 12L, OrdKind: S(r, 6), Source: S(r, 7),
                                      WhId: r.IsDBNull(8) ? (long?)null : L(r, 8), Installer: S(r, 9),
                                      InstEmpId: r.IsDBNull(10) ? (long?)null : L(r, 10), DeductStock: L(r, 11) == 1),
                                ("$o", cur.OrderId), ("$oldCust", cur.CustId)).SingleOrDefault();

                            if (ord.Id > 0)
                            {
                                var ordSaleLockedOrPaid = N(c, t, @"SELECT COUNT(*) FROM invoices i
                                    WHERE i.v7_order_id=$o AND i.invoice_type='SALE' AND i.deleted_at IS NULL AND i.status<>'VOID'
                                      AND (i.is_locked=1 OR EXISTS (SELECT 1 FROM payment_allocations pa WHERE pa.invoice_id=i.id AND pa.deleted_at IS NULL AND pa.allocated_vnd>0))",
                                    ("$o", ord.Id)) > 0;

                                if (!isMain && ordSaleLockedOrPaid)
                                {
                                    preservedHistoryCount++;
                                }
                                else
                                {
                                    DateTime? ordDt = DateTime.TryParse(ord.OrdDate, out var pod) ? pod : null;
                                    var isCommOrd = ord.NoInst || string.Equals(ord.OrdKind, "COMMERCIAL", StringComparison.OrdinalIgnoreCase);
                                    var priceMode = isCommOrd ? "STANDARD" : "INSTALLED";
                                    var effOrdDur = isCommOrd ? 12L : ord.DurMonths;
                                    var otherActs = N(c, t, "SELECT COUNT(*) FROM activations WHERE v7_order_id=$o AND id<>$a AND deleted_at IS NULL",
                                        ("$o", ord.Id), ("$a", cur.Id));

                                    if (otherActs == 0 && ord.Qty <= 1)
                                    {
                                        // Đơn 1 thiết bị: chuyển toàn bộ đơn hàng & hóa đơn SALE sang đơn vị mới theo giá chuẩn Nhóm KH mới
                                        var ordLines = QueryTx(c, t, @"SELECT l.id, l.product_id, l.quantity, p.name
                                            FROM v7_order_lines l JOIN products p ON p.id=l.product_id
                                            WHERE l.order_id=$o AND l.deleted_at IS NULL",
                                            r => (LineId: L(r, 0), ProdId: L(r, 1), Qty: L(r, 2), ProdName: S(r, 3)),
                                            ("$o", ord.Id));
                                        long newOrderTotal = 0;
                                        var repricedLines = new List<(long ProdId, string ProdName, long Qty, long UnitPrice)>();
                                        foreach (var ln in ordLines)
                                        {
                                            var unitPr = GroupPriceResolver.ResolveOrderUnitPriceForDuration(c, t, targetCust.Id, ln.ProdId, priceMode, effOrdDur, ordDt);
                                            Exec(c, t, "UPDATE v7_order_lines SET unit_price_vnd=$pr WHERE id=$lid", ("$pr", unitPr), ("$lid", ln.LineId));
                                            newOrderTotal += unitPr * ln.Qty;
                                            repricedLines.Add((ln.ProdId, ln.ProdName, ln.Qty, unitPr));
                                        }
                                        Exec(c, t, "UPDATE v7_orders SET customer_id=$cust, seller_record_id=$seller, sale_source=CASE WHEN $src<>'' THEN $src ELSE sale_source END, unit_price_vnd=$tot WHERE id=$o",
                                            ("$cust", targetCust.Id), ("$seller", resolvedSellerId), ("$src", resolvedNewSellerLabel), ("$tot", newOrderTotal), ("$o", ord.Id));
                                        Exec(c, t, @"UPDATE inventory_transactions SET customer_id=$cust
                                            WHERE movement_type='SALE_OUT'
                                              AND id IN (SELECT l.transaction_id FROM inventory_transaction_lines l JOIN v7_stock_effects e ON e.stock_unit_id=l.stock_unit_id WHERE e.order_id=$o)",
                                            ("$cust", targetCust.Id), ("$o", ord.Id));

                                        var saleInvs = QueryTx(c, t, @"SELECT id, COALESCE(offset_vnd,0), is_locked
                                            FROM invoices
                                            WHERE v7_order_id=$o AND invoice_type='SALE' AND deleted_at IS NULL AND status<>'VOID'",
                                            r => (Id: L(r, 0), Offset: L(r, 1), Locked: L(r, 2) == 1), ("$o", ord.Id));
                                        foreach (var sInv in saleInvs)
                                        {
                                            if (!isMain && sInv.Locked) continue;
                                            var linePrefix = isCommOrd ? "Thiết bị (Không tính công lắp)" : "Thiết bị & lắp đặt";
                                            foreach (var grp in repricedLines.GroupBy(x => x.ProdId))
                                            {
                                                var first = grp.First();
                                                Exec(c, t, "UPDATE invoice_lines SET description=$desc, unit_price_vnd=$pr WHERE invoice_id=$i AND product_id=$p AND deleted_at IS NULL",
                                                    ("$desc", $"{linePrefix}: {first.ProdName}"), ("$pr", first.UnitPrice), ("$i", sInv.Id), ("$p", first.ProdId));
                                            }
                                            var sAllocs = QueryTx(c, t, "SELECT payment_id FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", r => L(r, 0), ("$i", sInv.Id));
                                            foreach (var pid in sAllocs.Distinct())
                                            {
                                                Exec(c, t, "UPDATE payments SET customer_id=$cust, payee_name=$payee WHERE id=$p AND deleted_at IS NULL",
                                                    ("$cust", targetCust.Id), ("$payee", targetCust.Name), ("$p", pid));
                                            }
                                            var sPaid = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", sInv.Id));
                                            var sSettled = sPaid + sInv.Offset;
                                            var sNextSt = newOrderTotal <= 0 ? "PAID" : (sSettled <= 0 ? "OPEN" : (sSettled >= newOrderTotal ? "PAID" : "PARTIAL"));
                                            Exec(c, t, "UPDATE invoices SET customer_id=$cust, amount_vnd=$amt, status=$st WHERE id=$i",
                                                ("$cust", targetCust.Id), ("$amt", newOrderTotal), ("$st", sNextSt), ("$i", sInv.Id));
                                            syncedInvoiceCount++;
                                        }
                                    }
                                    else
                                    {
                                        // Đơn gộp nhiều thiết bị: giảm trừ 1 xe khỏi đơn cũ & sinh tự động 1 Đơn riêng (SO7/TM7) + Hóa đơn riêng cho Đại lý/HTX mới theo giá Nhóm KH mới
                                        var cleanImei = StripDelSuffix(cur.Imei);
                                        var matchedLine = QueryTx(c, t, @"SELECT id, unit_price_vnd, COALESCE(unit_cost_snapshot_vnd,0)
                                            FROM v7_order_lines
                                            WHERE order_id=$o AND deleted_at IS NULL AND (stock_unit_id=$s OR LOWER(TRIM(COALESCE(imei,'')))=LOWER($imei))
                                            ORDER BY id ASC LIMIT 1",
                                            r => (Id: L(r, 0), OldPrice: L(r, 1), UnitCost: L(r, 2)),
                                            ("$o", ord.Id), ("$s", cur.StockUnitId), ("$imei", cleanImei)).FirstOrDefault();

                                        if (matchedLine.Id > 0)
                                        {
                                            var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                                            Exec(c, t, "UPDATE v7_order_lines SET imei=NULL, stock_unit_id=NULL, activation_id=NULL, deleted_at=$now WHERE id=$lid", ("$now", nowIso), ("$lid", matchedLine.Id));
                                            RecalculateV7OrderHeaderFromLines(c, t, ord.Id);

                                            var oldSaleInv = QueryTx(c, t, @"SELECT id, amount_vnd, COALESCE(offset_vnd,0), is_locked
                                                FROM invoices WHERE v7_order_id=$o AND invoice_type='SALE' AND deleted_at IS NULL AND status<>'VOID'
                                                ORDER BY id DESC LIMIT 1",
                                                r => (Id: L(r, 0), Amt: L(r, 1), Offset: L(r, 2), Locked: L(r, 3) == 1), ("$o", ord.Id)).FirstOrDefault();
                                            if (oldSaleInv.Id > 0 && (isMain || !oldSaleInv.Locked))
                                            {
                                                var remAmt = Math.Max(0, oldSaleInv.Amt - matchedLine.OldPrice);
                                                var remPaid = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", oldSaleInv.Id));
                                                var remSettled = remPaid + oldSaleInv.Offset;
                                                var remSt = remAmt <= 0 ? "VOID" : (remSettled <= 0 ? "OPEN" : (remSettled >= remAmt ? "PAID" : "PARTIAL"));
                                                Exec(c, t, "UPDATE invoices SET amount_vnd=$amt, status=$st WHERE id=$i", ("$amt", remAmt), ("$st", remSt), ("$i", oldSaleInv.Id));
                                                var il = QueryTx(c, t, "SELECT id, quantity FROM invoice_lines WHERE invoice_id=$i AND product_id=$p AND deleted_at IS NULL ORDER BY id DESC LIMIT 1",
                                                    r => (Id: L(r, 0), Qty: L(r, 1)), ("$i", oldSaleInv.Id), ("$p", cur.ProdId)).FirstOrDefault();
                                                if (il.Id > 0)
                                                {
                                                    if (il.Qty > 1) Exec(c, t, "UPDATE invoice_lines SET quantity=quantity-1 WHERE id=$id", ("$id", il.Id));
                                                    else Exec(c, t, "UPDATE invoice_lines SET deleted_at=$now WHERE id=$id", ("$now", nowIso), ("$id", il.Id));
                                                }
                                                syncedInvoiceCount++;
                                            }

                                            var newUnitPrice = GroupPriceResolver.ResolveOrderUnitPriceForDuration(c, t, targetCust.Id, cur.ProdId, priceMode, effOrdDur, ordDt);
                                            var splitKind = isCommOrd ? "COMMERCIAL" : "INSTALL";
                                            var splitPrefix = isCommOrd ? "TM7" : "SO7";
                                            var splitNote = $"Tách xe IMEI {cleanImei}{(string.IsNullOrWhiteSpace(effPlate) ? "" : $" ({effPlate})")} từ đơn {ord.Code} sang {targetCust.Name}";

                                            Exec(c, t, @"INSERT INTO v7_orders(code,order_kind,customer_id,seller_id,seller_record_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,source,status,warehouse_id,installer,installer_employee_id,installer_fee_vnd,no_install_fee,contact_name,customer_phone,sale_source,duration_months,deduct_stock,collect_on_delivery,plate_no,vin_no,imei,notes,activated_at)
                                                VALUES(lower(hex(randomblob(16))),$kind,$c,$actor,$seller,$p,1,$price,$cost,$src,'PENDING',$wh,$inst,$emp,0,$noInst,$owner,$phone,$saleSrc,$dur,$deduct,0,$plate,$vin,$imei,$note,$act)",
                                                ("$kind", splitKind), ("$c", targetCust.Id), ("$actor", effActor > 0 ? effActor : 1), ("$seller", resolvedSellerId),
                                                ("$p", cur.ProdId), ("$price", newUnitPrice), ("$cost", matchedLine.UnitCost), ("$src", ord.Source),
                                                ("$wh", ord.WhId), ("$inst", ord.Installer), ("$emp", ord.InstEmpId), ("$noInst", isCommOrd ? 1 : 0),
                                                ("$owner", effOwner), ("$phone", effPhone), ("$saleSrc", resolvedNewSellerLabel), ("$dur", effOrdDur),
                                                ("$deduct", ord.DeductStock ? 1 : 0), ("$plate", effPlate), ("$vin", effVin), ("$imei", cleanImei),
                                                ("$note", splitNote), ("$act", actStr));
                                            var splitOrdId = N(c, t, "SELECT last_insert_rowid()");
                                            var splitOrdCode = $"{splitPrefix}-{splitOrdId:000000}";
                                            Exec(c, t, "UPDATE v7_orders SET code=$code WHERE id=$id", ("$code", splitOrdCode), ("$id", splitOrdId));
                                            Exec(c, t, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,installer_fee_vnd,imei,plate_no,vin_no,stock_unit_id,activation_id)
                                                VALUES($o,$p,1,$price,$cost,0,$imei,$plate,$vin,$sid,$aid)",
                                                ("$o", splitOrdId), ("$p", cur.ProdId), ("$price", newUnitPrice), ("$cost", matchedLine.UnitCost),
                                                ("$imei", cleanImei), ("$plate", effPlate), ("$vin", effVin), ("$sid", cur.StockUnitId), ("$aid", cur.Id));
                                            Exec(c, t, "UPDATE v7_orders SET status='COMPLETED', completed_at=CURRENT_TIMESTAMP WHERE id=$id", ("$id", splitOrdId));
                                            Exec(c, t, "UPDATE v7_stock_effects SET order_id=$newOrd WHERE stock_unit_id=$sid AND deleted_at IS NULL", ("$newOrd", splitOrdId), ("$sid", cur.StockUnitId));
                                            Exec(c, t, "UPDATE activations SET v7_order_id=$newOrd WHERE id=$a", ("$newOrd", splitOrdId), ("$a", cur.Id));

                                            if (newUnitPrice > 0)
                                            {
                                                var splitInvNo = "HD-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                                                var splitInvDesc = $"{(isCommOrd ? "Thiết bị (Không tính công lắp)" : "Thiết bị & lắp đặt")}: {cur.ProdName} ({splitOrdCode})";
                                                Exec(c, t, @"INSERT INTO invoices(invoice_no,invoice_type,customer_id,v7_order_id,issued_at,due_at,amount_vnd,notes)
                                                    VALUES($no,'SALE',$c,$ord,$issued,date($issued,'+30 days'),$amt,$note)",
                                                    ("$no", splitInvNo), ("$c", targetCust.Id), ("$ord", splitOrdId), ("$issued", ord.OrdDate), ("$amt", newUnitPrice), ("$note", $"Đơn hàng {splitOrdCode} — {splitNote}"));
                                                var splitInvId = N(c, t, "SELECT last_insert_rowid()");
                                                Exec(c, t, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,1,$u)",
                                                    ("$i", splitInvId), ("$d", splitInvDesc), ("$p", cur.ProdId), ("$u", newUnitPrice));
                                                syncedInvoiceCount++;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }

                    SyncUnlockedSellerCommissionInvoices(c, t);
                }

                var actorLabel = effActor > 0
                    ? QueryTx(c, t, "SELECT CASE WHEN COALESCE(TRIM(display_name),'')<>'' THEN TRIM(display_name) || ' (' || username || ')' ELSE username END FROM app_users WHERE id=$u", r => S(r, 0), ("$u", effActor)).FirstOrDefault() ?? $"User#{effActor}"
                    : "Hệ thống";
                var cleanImeiForLog = StripDelSuffix(cur.Imei);
                var diffParts = new List<string>();
                if (!cur.IsPreDeclared && !string.Equals(cur.ExpiresAt, expStr, StringComparison.OrdinalIgnoreCase))
                    diffParts.Add($"Ngày hết hạn (Gia hạn): {(string.IsNullOrWhiteSpace(cur.ExpiresAt) ? "—" : cur.ExpiresAt)} → {expStr}");
                if (!cur.IsPreDeclared && !string.Equals(cur.OldActAt, actStr, StringComparison.OrdinalIgnoreCase))
                    diffParts.Add($"Ngày kích hoạt: {(string.IsNullOrWhiteSpace(cur.OldActAt) ? "—" : cur.OldActAt)} → {actStr}");
                if (plateNo is not null && !string.Equals(cur.OldPlate, effPlate, StringComparison.Ordinal))
                    diffParts.Add($"Biển số: {(string.IsNullOrWhiteSpace(cur.OldPlate) ? "—" : cur.OldPlate)} → {(string.IsNullOrWhiteSpace(effPlate) ? "—" : effPlate)}");
                if (ownerName is not null && !string.Equals(cur.OldOwner, effOwner, StringComparison.Ordinal))
                    diffParts.Add($"Chủ xe: {(string.IsNullOrWhiteSpace(cur.OldOwner) ? "—" : cur.OldOwner)} → {(string.IsNullOrWhiteSpace(effOwner) ? "—" : effOwner)}");
                if (ownerPhone is not null && !string.Equals(cur.OldPhone, effPhone, StringComparison.Ordinal))
                    diffParts.Add($"SĐT: {(string.IsNullOrWhiteSpace(cur.OldPhone) ? "—" : cur.OldPhone)} → {(string.IsNullOrWhiteSpace(effPhone) ? "—" : effPhone)}");
                if (vinNo is not null && !string.Equals(cur.OldVin, effVin, StringComparison.Ordinal))
                    diffParts.Add($"Số khung/TT phụ: {(string.IsNullOrWhiteSpace(cur.OldVin) ? "—" : cur.OldVin)} → {(string.IsNullOrWhiteSpace(effVin) ? "—" : effVin)}");
                if (resolvedSellerId.HasValue && resolvedSellerId.Value != cur.OldSellerId)
                {
                    var newSellerLabel = QueryTx(c, t, "SELECT code||' — '||full_name FROM v7_sellers WHERE id=$id", r => S(r, 0), ("$id", resolvedSellerId.Value)).FirstOrDefault() ?? $"#{resolvedSellerId.Value}";
                    diffParts.Add($"NV bán hàng: {(string.IsNullOrWhiteSpace(cur.OldSellerLabel) ? "Chưa gán" : cur.OldSellerLabel)} → {newSellerLabel}");
                }
                if (!cur.IsPreDeclared && normStatus is not null && !string.Equals(cur.OldStatus, effStatus, StringComparison.OrdinalIgnoreCase))
                    diffParts.Add($"Trạng thái: {(cur.OldStatus == "DISABLED" ? "Khoá" : "Hoạt động")} → {(effStatus == "DISABLED" ? "Khoá" : "Hoạt động")}");
                if (notes is not null && !string.Equals(cur.OldNotes, effNotes, StringComparison.Ordinal))
                    diffParts.Add($"Ghi chú: {(string.IsNullOrWhiteSpace(cur.OldNotes) ? "—" : cur.OldNotes)} → {(string.IsNullOrWhiteSpace(effNotes) ? "—" : effNotes)}");

                var diffSummary = diffParts.Count > 0
                    ? string.Join(" · ", diffParts)
                    : $"Xác nhận lưu giữ nguyên (Kích hoạt: {actStr} → Hết hạn: {expStr})";

                if (isTransferring)
                {
                    var oldSellerDisp = string.IsNullOrWhiteSpace(cur.OldSellerLabel) ? "Chưa gán" : cur.OldSellerLabel;
                    var newSellerDisp = string.IsNullOrWhiteSpace(resolvedNewSellerLabel) ? "Chưa gán" : resolvedNewSellerLabel;
                    var priceDiffSeg = $"Giá lắp đặt: {oldInstPrice:N0} ₫ → {previewNewInstPrice:N0} ₫ · Giá thương mại: {oldStdPrice:N0} ₫ → {previewNewStdPrice:N0} ₫ · Giá gia hạn 12T: {oldRenPrice:N0} ₫ → {previewNewRenewalPrice:N0} ₫";
                    var syncSeg = syncUnpaidOrdersAndInvoices
                        ? $"Đồng bộ {syncedRenewalCount} đợt GH & {syncedInvoiceCount} HĐ công nợ chưa thu" + (preservedHistoryCount > 0 ? $" (giữ nguyên {preservedHistoryCount} chứng từ lịch sử đã thu/khóa của KH cũ)" : "")
                        : "Chế độ chỉ chuyển hồ sơ xe từ hiện tại (giữ nguyên chứng từ lịch sử)";

                    Log(c, t, "TRANSFER_DEVICE", "ACTIVATION", activationId,
                        $"[{actorLabel}] Chuyển đơn vị thiết bị {(cur.IsPreDeclared ? $"Chờ lắp ({effPlate})" : $"IMEI {cleanImeiForLog}")} ({cur.DevLabel}): ĐV/KH: [{cur.CustName}] → [{targetCust.Name}] · NV bán hàng: {oldSellerDisp} → {newSellerDisp} · {priceDiffSeg} · {syncSeg}" + (diffParts.Count > 0 ? $" · {string.Join(" · ", diffParts)}" : ""));
                }
                else
                {
                    Log(c, t, "UPDATE_ACTIVATION", "ACTIVATION", activationId,
                        $"[{actorLabel}] Cập nhật thiết bị {(cur.IsPreDeclared ? $"Chờ lắp ({effPlate})" : $"IMEI {cleanImeiForLog}")} ({cur.DevLabel} · {targetCust.Name}): {diffSummary}");
                }

                return isTransferring
                    ? $"Đã chuyển thiết bị {(cur.IsPreDeclared ? effPlate : $"IMEI {cleanImeiForLog}")} từ [{cur.CustName}] sang [{targetCust.Name}] · Áp ngay bảng giá Nhóm KH mới (Giá lắp: {previewNewInstPrice:N0} ₫ · Thương mại: {previewNewStdPrice:N0} ₫ · Gia hạn 12T: {previewNewRenewalPrice:N0} ₫) · Đồng bộ {syncedInvoiceCount} HĐ / {syncedRenewalCount} đợt GH{(preservedHistoryCount > 0 ? $" (giữ nguyên {preservedHistoryCount} chứng từ lịch sử đã thu/khóa)" : "")} — Đã lưu Log Trước → Sau."
                    : $"Đã cập nhật thành công thiết bị {(cur.IsPreDeclared ? effPlate : cleanImeiForLog)} ({diffSummary}) — Đã lưu vết vào Nhật ký hệ thống.";
            });

            NotifyDevicesChanged();
            return summaryMessage;
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public void SetDeviceLock(long activationId, bool locked)
    {
        Tx((c, t) =>
        {
            var cur = QueryTx(c, t, @"SELECT a.id, u.imei, COALESCE(a.plate_no,'')
                FROM activations a JOIN stock_units u ON u.id=a.stock_unit_id
                WHERE a.id=$id AND a.deleted_at IS NULL",
                r => (Id: L(r, 0), Imei: S(r, 1), Plate: S(r, 2)), ("$id", activationId)).SingleOrDefault();
            if (cur.Id == 0)
                throw new InvalidOperationException("Không tìm thấy thiết bị kích hoạt.");

            var nextStatus = locked ? "DISABLED" : "ACTIVE";
            Exec(c, t, @"UPDATE activations
                SET status=$st, updated_at=datetime('now'), updated_by=$actor
                WHERE id=$id",
                ("$st", nextStatus), ("$actor", ActorId > 0 ? ActorId : null), ("$id", activationId));

            var label = string.IsNullOrWhiteSpace(cur.Plate) ? cur.Imei : $"{cur.Imei} ({cur.Plate})";
            Log(c, t, locked ? "LOCK_DEVICE" : "UNLOCK_DEVICE", "ACTIVATION", activationId,
                locked ? $"Khóa thiết bị {label}" : $"Mở khóa thiết bị {label} để cho phép hoạt động / gia hạn");
            return 0;
        });
        NotifyDevicesChanged();
    }

    public int UnlockAllLockedDevices()
    {
        var unlocked = Tx((c, t) =>
        {
            var cnt = (int)N(c, t, "SELECT COUNT(*) FROM activations WHERE status='DISABLED' AND COALESCE(is_pre_declared,0)=0 AND deleted_at IS NULL");
            if (cnt > 0)
            {
                Exec(c, t, @"UPDATE activations
                    SET status='ACTIVE', updated_at=datetime('now'), updated_by=$actor
                    WHERE status='DISABLED' AND COALESCE(is_pre_declared,0)=0 AND deleted_at IS NULL",
                    ("$actor", ActorId > 0 ? ActorId : null));
                Log(c, t, "UNLOCK_ALL_DEVICES", "ACTIVATION", 0, $"Mở khóa đồng loạt {cnt} thiết bị để cho phép gia hạn");
            }
            return cnt;
        });
        if (unlocked > 0) NotifyDevicesChanged();
        return unlocked;
    }

    public List<RenewalCancelReasonVm> RenewalCancelReasons(bool includeInactive = true)
    {
        using var c = Open();
        var cols = Query(c, "PRAGMA table_info(renewal_cancel_reasons)", r => S(r, 1));
        if (cols.Count == 0) return [];
        var hasDel = cols.Any(x => string.Equals(x, "deleted_at", StringComparison.OrdinalIgnoreCase));
        var whereSql = $"WHERE 1=1 {(hasDel ? "AND r.deleted_at IS NULL" : "")} {(includeInactive ? "" : "AND COALESCE(r.is_active,1)=1")}";
        return Query(c, $@"
            SELECT r.id,
                   COALESCE(r.code, ''),
                   r.name,
                   COALESCE(r.description, ''),
                   COALESCE(r.sort_order, 10),
                   COALESCE(r.is_active, 1),
                   (SELECT COUNT(*) FROM activations a
                    WHERE a.deleted_at IS NULL
                      AND COALESCE(a.is_renewal_cancelled, 0) = 1
                      AND (a.cancel_reason_id = r.id OR (a.cancel_reason_id IS NULL AND LOWER(TRIM(COALESCE(a.cancel_reason,''))) LIKE LOWER(TRIM(r.name)) || '%')))
            FROM renewal_cancel_reasons r
            {whereSql}
            ORDER BY COALESCE(r.is_active,1) DESC, COALESCE(r.sort_order,10) ASC, r.id ASC",
            r => new RenewalCancelReasonVm(
                L(r, 0),
                S(r, 1),
                S(r, 2),
                S(r, 3),
                (int)L(r, 4),
                L(r, 5) == 1,
                L(r, 6)));
    }

    public long SaveRenewalCancelReason(long? id, string name, string description = "", int sortOrder = 10, bool isActive = true, long actorId = 0)
    {
        var cleanName = (name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanName))
            throw new InvalidOperationException("Vui lòng nhập nội dung Lý do hủy gia hạn.");
        var cleanDesc = (description ?? "").Trim();
        var effSort = Math.Clamp(sortOrder, 1, 9999);

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        if (effActor > 0) ActorId = effActor;
        using var scope = effActor > 0 ? AuditRuntime.As(effActor) : null;
        try
        {
            return Tx((c, t) =>
            {
                var cols = QueryAny(c, t, "PRAGMA table_info(renewal_cancel_reasons)", r => S(r, 1));
                var hasDel = cols.Any(x => string.Equals(x, "deleted_at", StringComparison.OrdinalIgnoreCase));
                var delCond = hasDel ? "AND deleted_at IS NULL" : "";

                if (id is > 0)
                {
                    var oldRow = QueryTx(c, t, $"SELECT id, name FROM renewal_cancel_reasons WHERE id=$id {delCond}",
                        r => (Id: L(r, 0), Name: S(r, 1)), ("$id", id.Value)).SingleOrDefault();
                    if (oldRow.Id == 0)
                        throw new InvalidOperationException("Không tìm thấy lý do hủy gia hạn cần cập nhật.");
                    if (N(c, t, $"SELECT COUNT(*) FROM renewal_cancel_reasons WHERE LOWER(TRIM(name))=LOWER($n) AND id<>$id {delCond}", ("$n", cleanName), ("$id", id.Value)) > 0)
                        throw new InvalidOperationException($"Lý do '{cleanName}' đã tồn tại trong danh mục.");

                    Exec(c, t, @"UPDATE renewal_cancel_reasons
                        SET name=$n, description=$d, sort_order=$s, is_active=$act
                        WHERE id=$id",
                        ("$n", cleanName), ("$d", cleanDesc), ("$s", effSort), ("$act", isActive ? 1 : 0), ("$id", id.Value));

                    // Nếu đổi tên lý do gốc, đồng bộ phần tên lý do trên các thiết bị đang dùng mã lý do này (giữ nguyên hậu tố ghi chú nếu có)
                    if (!string.Equals(oldRow.Name, cleanName, StringComparison.Ordinal))
                    {
                        Exec(c, t, @"UPDATE activations
                            SET cancel_reason = CASE
                                WHEN cancel_reason = $old THEN $new
                                WHEN cancel_reason LIKE $old || ' — %' THEN $new || SUBSTR(cancel_reason, LENGTH($old) + 1)
                                ELSE cancel_reason END
                            WHERE cancel_reason_id = $id AND COALESCE(is_renewal_cancelled, 0) = 1 AND deleted_at IS NULL",
                            ("$old", oldRow.Name), ("$new", cleanName), ("$id", id.Value));
                    }

                    Log(c, t, "SAVE_CANCEL_REASON", "RENEWAL_CANCEL_REASON", id.Value,
                        $"Cập nhật lý do hủy gia hạn #{id.Value}: '{oldRow.Name}' → '{cleanName}' ({(isActive ? "Đang dùng" : "Ngừng dùng")})");
                    return id.Value;
                }
                else
                {
                    if (N(c, t, $"SELECT COUNT(*) FROM renewal_cancel_reasons WHERE LOWER(TRIM(name))=LOWER($n) {delCond}", ("$n", cleanName)) > 0)
                        throw new InvalidOperationException($"Lý do '{cleanName}' đã tồn tại trong danh mục.");

                    var seq = N(c, t, "SELECT COALESCE(MAX(id), 0) + 1 FROM renewal_cancel_reasons");
                    var code = $"LY_DO_{seq:D2}";
                    Exec(c, t, @"INSERT INTO renewal_cancel_reasons(code,name,description,sort_order,is_active)
                        VALUES($c,$n,$d,$s,$act)",
                        ("$c", code), ("$n", cleanName), ("$d", cleanDesc), ("$s", effSort), ("$act", isActive ? 1 : 0));
                    var newId = N(c, t, "SELECT last_insert_rowid()");
                    Log(c, t, "SAVE_CANCEL_REASON", "RENEWAL_CANCEL_REASON", newId,
                        $"Thêm mới lý do hủy gia hạn #{newId}: '{cleanName}'");
                    return newId;
                }
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public string CancelDeviceRenewal(long activationId, long reasonId, string? extraNote = null, long actorId = 0)
    {
        if (activationId <= 0)
            throw new InvalidOperationException("Không xác định được thiết bị cần hủy gia hạn.");
        if (reasonId <= 0)
            throw new InvalidOperationException("Vui lòng chọn Lý do hủy gia hạn.");

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        if (effActor > 0) ActorId = effActor;
        using var scope = effActor > 0 ? AuditRuntime.As(effActor) : null;
        try
        {
            var msg = Tx((c, t) =>
            {
                var dev = QueryTx(c, t, @"SELECT a.id, u.imei, COALESCE(a.plate_no,''), COALESCE(a.expires_at,''),
                        COALESCE(a.is_pre_declared, 0), COALESCE(a.is_renewal_cancelled, 0), COALESCE(a.cancel_reason, ''),
                        COALESCE(NULLIF(a.agency_name,''), cu.name, '')
                    FROM activations a
                    JOIN stock_units u ON u.id = a.stock_unit_id
                    LEFT JOIN customers cu ON cu.id = a.customer_id
                    WHERE a.id = $id AND a.deleted_at IS NULL",
                    r => (Id: L(r, 0), Imei: S(r, 1), Plate: S(r, 2), ExpiresAt: S(r, 3),
                          PreDec: L(r, 4) == 1, AlreadyCancelled: L(r, 5) == 1, OldReason: S(r, 6), CustName: S(r, 7)),
                    ("$id", activationId)).SingleOrDefault();
                if (dev.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy hồ sơ thiết bị.");
                if (dev.PreDec)
                    throw new InvalidOperationException("Hồ sơ xe mới khai báo chờ lắp đặt không thuộc diện hủy gia hạn.");

                if (!dev.AlreadyCancelled)
                {
                    if (!DateTime.TryParse(dev.ExpiresAt, out var expDt) || (expDt.Date - DateTime.Today).Days >= 0)
                        throw new InvalidOperationException("Chỉ thực hiện Hủy gia hạn đối với thiết bị đã Hết hạn.");
                }

                var reason = QueryTx(c, t, "SELECT id, name FROM renewal_cancel_reasons WHERE id=$rid",
                    r => (Id: L(r, 0), Name: S(r, 1)), ("$rid", reasonId)).SingleOrDefault();
                if (reason.Id == 0)
                    throw new InvalidOperationException("Lý do hủy gia hạn đã chọn không hợp lệ.");

                var cleanExtra = (extraNote ?? "").Trim();
                var fullReasonText = string.IsNullOrWhiteSpace(cleanExtra)
                    ? reason.Name.Trim()
                    : $"{reason.Name.Trim()} — {cleanExtra}";
                var nowVnSql = VnDateTimeHelper.NowSql();

                Exec(c, t, @"UPDATE activations
                    SET is_renewal_cancelled = 1,
                        cancel_reason_id = $rid,
                        cancel_reason = $rtxt,
                        cancelled_renewal_at = $at,
                        cancelled_renewal_by = $actor,
                        updated_at = datetime('now'),
                        updated_by = $actor
                    WHERE id = $id",
                    ("$rid", reason.Id),
                    ("$rtxt", fullReasonText),
                    ("$at", nowVnSql),
                    ("$actor", effActor > 0 ? effActor : null),
                    ("$id", activationId));

                Exec(c, t, @"INSERT INTO renewal_cancellation_logs(activation_id,action,reason_id,reason_text,note,occurred_at,actor_user_id)
                    VALUES($a,$act,$rid,$rtxt,$note,$at,$actor)",
                    ("$a", activationId),
                    ("$act", dev.AlreadyCancelled ? "UPDATE_REASON" : "CANCEL"),
                    ("$rid", reason.Id),
                    ("$rtxt", fullReasonText),
                    ("$note", cleanExtra),
                    ("$at", nowVnSql),
                    ("$actor", effActor > 0 ? effActor : null));

                var devTitle = string.IsNullOrWhiteSpace(dev.Plate) ? dev.Imei : $"{dev.Plate} · {dev.Imei}";
                Log(c, t, "CANCEL_RENEWAL", "ACTIVATION", activationId,
                    dev.AlreadyCancelled
                        ? $"Cập nhật lý do hủy gia hạn thiết bị {devTitle} ({dev.CustName}): '{dev.OldReason}' → '{fullReasonText}'"
                        : $"Hủy gia hạn thiết bị {devTitle} ({dev.CustName} · Hết hạn: {dev.ExpiresAt}) — Lý do: {fullReasonText}");

                return dev.AlreadyCancelled
                    ? $"Đã cập nhật lý do hủy gia hạn cho thiết bị {devTitle}: {fullReasonText}."
                    : $"Đã chuyển thiết bị {devTitle} sang trạng thái Hủy gia hạn — Lý do: {fullReasonText}.";
            });

            NotifyDevicesChanged();
            return msg;
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public string RestoreCancelledDeviceRenewal(long activationId, string? note = null, long actorId = 0)
    {
        if (activationId <= 0)
            throw new InvalidOperationException("Không xác định được thiết bị cần khôi phục gia hạn.");

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        if (effActor > 0) ActorId = effActor;
        using var scope = effActor > 0 ? AuditRuntime.As(effActor) : null;
        try
        {
            var msg = Tx((c, t) =>
            {
                var dev = QueryTx(c, t, @"SELECT a.id, u.imei, COALESCE(a.plate_no,''), COALESCE(a.is_renewal_cancelled,0), COALESCE(a.cancel_reason,''), COALESCE(NULLIF(a.agency_name,''), cu.name, '')
                    FROM activations a
                    JOIN stock_units u ON u.id = a.stock_unit_id
                    LEFT JOIN customers cu ON cu.id = a.customer_id
                    WHERE a.id = $id AND a.deleted_at IS NULL",
                    r => (Id: L(r, 0), Imei: S(r, 1), Plate: S(r, 2), Cancelled: L(r, 3) == 1, OldReason: S(r, 4), CustName: S(r, 5)),
                    ("$id", activationId)).SingleOrDefault();
                if (dev.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy hồ sơ thiết bị.");
                if (!dev.Cancelled)
                    throw new InvalidOperationException("Thiết bị này hiện không ở trạng thái Hủy gia hạn.");

                var cleanNote = (note ?? "").Trim();
                var nowVnSql = VnDateTimeHelper.NowSql();

                Exec(c, t, @"UPDATE activations
                    SET is_renewal_cancelled = 0,
                        cancel_reason_id = NULL,
                        cancel_reason = '',
                        cancelled_renewal_at = '',
                        cancelled_renewal_by = NULL,
                        updated_at = datetime('now'),
                        updated_by = $actor
                    WHERE id = $id",
                    ("$actor", effActor > 0 ? effActor : null),
                    ("$id", activationId));

                Exec(c, t, @"INSERT INTO renewal_cancellation_logs(activation_id,action,reason_id,reason_text,note,occurred_at,actor_user_id)
                    VALUES($a,'RESTORE',NULL,$old,$note,$at,$actor)",
                    ("$a", activationId),
                    ("$old", dev.OldReason),
                    ("$note", cleanNote),
                    ("$at", nowVnSql),
                    ("$actor", effActor > 0 ? effActor : null));

                var devTitle = string.IsNullOrWhiteSpace(dev.Plate) ? dev.Imei : $"{dev.Plate} · {dev.Imei}";
                Log(c, t, "RESTORE_RENEWAL", "ACTIVATION", activationId,
                    $"Khôi phục trạng thái chờ gia hạn cho thiết bị {devTitle} ({dev.CustName}) · Gỡ lý do hủy trước đó: '{dev.OldReason}'" + (string.IsNullOrWhiteSpace(cleanNote) ? "" : $" · Ghi chú: {cleanNote}"));

                return $"Đã khôi phục thiết bị {devTitle} về trạng thái Hết hạn (đã xóa trắng Lý do hủy, sẵn sàng lập Đơn gia hạn).";
            });

            NotifyDevicesChanged();
            return msg;
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public List<CancelledRenewalLogVm> CancelledRenewalHistory()
    {
        using var c = Open();
        if (N(c, null, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='renewal_cancellation_logs'") == 0)
            return [];
        var cols = Query(c, "PRAGMA table_info(renewal_cancellation_logs)", r => S(r, 1));
        var hasDel = cols.Any(x => string.Equals(x, "deleted_at", StringComparison.OrdinalIgnoreCase));
        return Query(c, $@"
            SELECT lg.id,
                   lg.activation_id,
                   COALESCE(lg.action, 'CANCEL'),
                   u.imei,
                   COALESCE(a.plate_no, ''),
                   COALESCE(NULLIF(a.device_type_label,''),
                     CASE WHEN p.sku='SP000001' THEN 'XANHGPS'
                          WHEN p.sku IN ('DX00002','SP000019') THEN 'NASAGPS'
                          WHEN p.sku='SP000005' THEN 'TDCGPS'
                          WHEN p.sku='SP000012' THEN 'AICAM'
                          WHEN p.sku='SP000006' THEN 'mGPS'
                          ELSE p.sku END),
                   p.sku,
                   COALESCE(NULLIF(a.agency_name,''), cu.name, ''),
                   COALESCE(a.owner_name, ''),
                   COALESCE(a.owner_phone, ''),
                   COALESCE(a.expires_at, ''),
                   lg.reason_id,
                   COALESCE(lg.reason_text, ''),
                   COALESCE(lg.note, ''),
                   COALESCE(lg.occurred_at, ''),
                   CASE
                     WHEN au.id IS NULL OR LOWER(COALESCE(au.username,''))='vanlt_it' THEN 'Hệ thống / Quản trị'
                     ELSE COALESCE(NULLIF(TRIM(au.display_name),''), au.username)
                   END,
                   CASE WHEN a.deleted_at IS NULL AND COALESCE(a.is_renewal_cancelled, 0) = 1 THEN 1 ELSE 0 END
            FROM renewal_cancellation_logs lg
            JOIN activations a ON a.id = lg.activation_id
            JOIN stock_units u ON u.id = a.stock_unit_id
            JOIN products p ON p.id = a.product_id
            LEFT JOIN customers cu ON cu.id = a.customer_id
            LEFT JOIN app_users au ON au.id = lg.actor_user_id
            WHERE 1=1 {(hasDel ? "AND lg.deleted_at IS NULL" : "")}
            ORDER BY lg.id DESC
            LIMIT 500",
            r => new CancelledRenewalLogVm(
                L(r, 0),
                L(r, 1),
                S(r, 2),
                StripDelSuffix(S(r, 3)),
                S(r, 4),
                S(r, 5),
                S(r, 6),
                S(r, 7),
                S(r, 8),
                S(r, 9),
                S(r, 10),
                r.IsDBNull(11) ? null : L(r, 11),
                S(r, 12),
                S(r, 13),
                VnDateTimeHelper.FormatDisplay(S(r, 14), false),
                S(r, 15),
                L(r, 16) == 1));
    }

    public bool IsMainDeveloperUser(long userId)
    {
        if (userId <= 0) return false;
        using var c = Open();
        return IsMainDeveloper(c, null, userId);
    }

    public bool CanSoftDeleteDeviceUser(long userId)
    {
        if (userId <= 0) return false;
        using var c = Open();
        return N(c, null, @"SELECT COUNT(*) FROM app_users u
            WHERE u.id=$u AND u.is_active=1 AND (
                u.is_owner=1
                OR LOWER(u.username)='vanlt_it'
                OR EXISTS (
                    SELECT 1 FROM user_roles ur JOIN roles r ON r.id=ur.role_id
                    WHERE ur.user_id=u.id AND UPPER(r.code) IN ('ADMIN','ACCOUNTANT')
                )
            )", ("$u", userId)) > 0;
    }

    public long PreviewRenewalPrice(long customerId, long productId)
    {
        if (customerId <= 0 || productId <= 0) return 0;
        using var c = Open();
        return GroupPriceResolver.ResolveRenewalPrice(c, null, customerId, productId);
    }

    public long PreviewRenewalPriceForDuration(long customerId, long productId, int durationMonths = 12, DateTime? baseExpiry = null, DateTime? customTargetExpiry = null)
    {
        if (customerId <= 0 || productId <= 0) return 0;
        using var c = Open();
        return GroupPriceResolver.ResolveRenewalPriceForDuration(c, null, customerId, productId, durationMonths, baseExpiry, customTargetExpiry);
    }

    public long PreviewOrderUnitPrice(long customerId, long productId, string priceMode = "INSTALLED", long durationMonths = 12)
    {
        if (customerId <= 0 || productId <= 0) return 0;
        using var c = Open();
        return GroupPriceResolver.ResolveOrderUnitPriceForDuration(c, null, customerId, productId, priceMode, durationMonths);
    }

    public List<(long Id, string Imei, string WarehouseName)> AvailableStockImeis(long productId = 0)
    {
        using var c = Open();
        return Query(c, @"SELECT u.id, u.imei, COALESCE(w.name,'Kho chính')
            FROM stock_units u
            LEFT JOIN warehouses w ON w.id=u.warehouse_id
            WHERE u.status='IN_STOCK' AND u.deleted_at IS NULL AND ($p=0 OR u.product_id=$p)
            ORDER BY u.id DESC LIMIT 300",
            r => (L(r, 0), S(r, 1), S(r, 2)),
            ("$p", productId));
    }

    public long CreateManualDeviceActivation(
        long customerId,
        long productId,
        string? imei,
        string? plateNo,
        string? ownerName,
        string? ownerPhone,
        string activatedAt,
        string expiresAt,
        long? sellerId,
        string? deviceTypeLabel,
        string? status,
        string? vinNo = null,
        string? notes = null)
    {
        var normImei = (imei ?? "").Trim().Replace(",", "").Replace(" ", "").ToUpperInvariant();
        var rawStatusUpper = (status ?? "").Trim().ToUpperInvariant();
        var isPreDeclared = rawStatusUpper == "PENDING_INSTALL" || (string.IsNullOrWhiteSpace(normImei) && string.IsNullOrWhiteSpace(rawStatusUpper));

        if (!isPreDeclared && string.IsNullOrWhiteSpace(normImei))
            throw new InvalidOperationException("Vui lòng nhập Số IMEI thiết bị khi khai báo thiết bị đã lắp đặt / đang hoạt động.");
        if (!isPreDeclared && normImei.Length > 64)
            throw new InvalidOperationException("Số IMEI thiết bị tối đa 64 ký tự.");
        if (!isPreDeclared && (normImei.StartsWith("KHO-", StringComparison.OrdinalIgnoreCase)
            || normImei.StartsWith("CHO-LAP-", StringComparison.OrdinalIgnoreCase)
            || normImei.StartsWith("SLOT-", StringComparison.OrdinalIgnoreCase)
            || normImei.StartsWith("TON-", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Mã IMEI này đang thuộc Tồn kho / Đơn ký gửi của TNM. Vui lòng tạo Đơn lắp đặt (SO7) hoặc Nghiệm thu Đơn ký gửi (KG7) để trừ kho và ghi nhận doanh thu đúng quy trình.");
        }
        if (customerId <= 0)
            throw new InvalidOperationException("Vui lòng chọn Đại lý / HTX / Khách hàng từ danh mục.");
        if (productId <= 0)
            throw new InvalidOperationException("Vui lòng chọn Sản phẩm / Dòng thiết bị từ danh mục.");

        var cleanPlate = (plateNo ?? "").Trim();
        var cleanVin = (vinNo ?? "").Trim();
        var cleanOwner = (ownerName ?? "").Trim();
        var cleanPhone = (ownerPhone ?? "").Trim();
        var cleanNotes = (notes ?? "").Trim();

        if (isPreDeclared && string.IsNullOrWhiteSpace(cleanPlate) && string.IsNullOrWhiteSpace(cleanVin) && string.IsNullOrWhiteSpace(cleanOwner))
            throw new InvalidOperationException("Khi khai báo xe trước khi có mã IMEI / Đơn lắp đặt, vui lòng nhập ít nhất Biển số xe, Số khung hoặc Tên chủ xe.");

        string actStr = "";
        string expStr = "";
        string dbStatus = "DISABLED";
        if (!isPreDeclared)
        {
            string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"];
            if (!DateTime.TryParseExact((activatedAt ?? "").Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var actDate))
                throw new InvalidOperationException("Ngày kích hoạt không hợp lệ.");
            if (!DateTime.TryParseExact((expiresAt ?? "").Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var expDate))
                throw new InvalidOperationException("Ngày hết hạn không hợp lệ.");
            actStr = actDate.ToString("yyyy-MM-dd");
            expStr = expDate.ToString("yyyy-MM-dd");
            dbStatus = rawStatusUpper is "DISABLED" or "LOCKED" or "KHOÁ" or "KHÓA" ? "DISABLED" : "ACTIVE";
        }

        const string StockProtectedErrorMsg = "Mã IMEI này đang thuộc Tồn kho / Đơn ký gửi của TNM. Vui lòng tạo Đơn lắp đặt (SO7) hoặc Nghiệm thu Đơn ký gửi (KG7) để trừ kho và ghi nhận doanh thu đúng quy trình.";

        var createdId = Tx((c, t) =>
        {
            var cust = QueryTx(c, t, "SELECT id, name FROM customers WHERE id=$id AND deleted_at IS NULL",
                r => (Id: L(r, 0), Name: S(r, 1)), ("$id", customerId)).SingleOrDefault();
            if (cust.Id == 0)
                throw new InvalidOperationException("Không tìm thấy Đại lý / Khách hàng đã chọn.");

            var prod = QueryTx(c, t, "SELECT id, sku, name, COALESCE(base_cost_vnd,0), COALESCE(is_serialized,0) FROM products WHERE id=$id AND deleted_at IS NULL",
                r => (Id: L(r, 0), Sku: S(r, 1), Name: S(r, 2), Cost: L(r, 3), IsSerialized: L(r, 4) == 1), ("$id", productId)).SingleOrDefault();
            if (prod.Id == 0)
                throw new InvalidOperationException("Không tìm thấy Sản phẩm thiết bị đã chọn.");
            if (!prod.IsSerialized)
                throw new InvalidOperationException($"Sản phẩm '{prod.Sku} — {prod.Name}' không quản lý theo IMEI. Vui lòng chọn sản phẩm thiết bị quản lý theo IMEI.");

            if (!isPreDeclared)
            {
                var dupAct = N(c, t, @"SELECT COUNT(*) FROM activations a
                    JOIN stock_units u ON u.id=a.stock_unit_id
                    WHERE LOWER(TRIM(u.imei))=LOWER($imei) AND a.deleted_at IS NULL",
                    ("$imei", normImei));
                if (dupAct > 0)
                    throw new InvalidOperationException($"Mã IMEI '{normImei}' đã tồn tại trong danh sách thiết bị đang hoạt động.");

                var onOpenOrder = N(c, t, @"SELECT COUNT(*) FROM v7_order_lines l
                    JOIN v7_orders o ON o.id=l.order_id
                    WHERE LOWER(TRIM(COALESCE(l.imei,'')))=LOWER($imei)
                      AND o.status NOT IN ('COMPLETED','CANCELLED')
                      AND o.deleted_at IS NULL AND l.deleted_at IS NULL",
                    ("$imei", normImei));
                if (onOpenOrder > 0)
                    throw new InvalidOperationException(StockProtectedErrorMsg);
            }

            var resolvedLabel = (deviceTypeLabel ?? "").Trim();
            if (string.IsNullOrWhiteSpace(resolvedLabel))
            {
                resolvedLabel = prod.Sku.ToUpperInvariant() switch
                {
                    "SP000001" => "XANHGPS",
                    "DX00002" or "SP000019" => "NASAGPS",
                    "SP000005" => "TDCGPS",
                    "SP000012" => "AICAM",
                    "SP000006" => "mGPS",
                    _ => prod.Sku
                };
            }

            long unitId;
            if (isPreDeclared)
            {
                var placeholderImei = "CHO-LAP-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
                Exec(c, t, @"INSERT INTO stock_units(product_id,imei,status,warehouse_id,customer_id,employee_id,created_at,updated_at)
                    VALUES($p,$imei,'INSTALLED',NULL,$c,NULL,datetime('now'),datetime('now'))",
                    ("$p", prod.Id), ("$imei", placeholderImei), ("$c", cust.Id));
                unitId = N(c, t, "SELECT last_insert_rowid()");
                normImei = placeholderImei;
            }
            else
            {
                var existingUnit = QueryTx(c, t, @"SELECT u.id, u.product_id, u.status, COALESCE(u.warehouse_id, 0), p.sku
                    FROM stock_units u JOIN products p ON p.id=u.product_id
                    WHERE LOWER(TRIM(u.imei))=LOWER($imei) AND u.deleted_at IS NULL
                    ORDER BY u.id DESC LIMIT 1",
                    r => (Id: L(r, 0), ProdId: L(r, 1), Status: S(r, 2), WhId: L(r, 3), Sku: S(r, 4)),
                    ("$imei", normImei)).FirstOrDefault();

                if (existingUnit.Id > 0)
                {
                    // Phương án 1 (Chuẩn ERP): Khai báo xe có sẵn IMEI tuyệt đối KHÔNG trừ tồn kho / ký gửi / kỹ thuật giữ / bảo hành
                    if (!string.Equals(existingUnit.Status, "INSTALLED", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(StockProtectedErrorMsg);

                    if (existingUnit.ProdId != prod.Id)
                    {
                        var hasTxLines = N(c, t, "SELECT COUNT(*) FROM inventory_transaction_lines WHERE stock_unit_id=$s AND deleted_at IS NULL", ("$s", existingUnit.Id)) > 0;
                        if (hasTxLines)
                            throw new InvalidOperationException($"Mã IMEI '{normImei}' đã được ghi nhận thuộc sản phẩm '{existingUnit.Sku}'. Vui lòng chọn đúng sản phẩm '{existingUnit.Sku}'.");
                        Exec(c, t, "UPDATE stock_units SET product_id=$p WHERE id=$id", ("$p", prod.Id), ("$id", existingUnit.Id));
                    }

                    Exec(c, t, @"UPDATE stock_units
                        SET imei=$imei, customer_id=$c, updated_at=datetime('now')
                        WHERE id=$id",
                        ("$imei", normImei), ("$c", cust.Id), ("$id", existingUnit.Id));
                    unitId = existingUnit.Id;
                }
                else
                {
                    // Giải phóng các bản ghi stock_units đã xóa mềm mang cùng IMEI (nếu có) để tránh xung đột UNIQUE(imei)
                    Exec(c, t, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE LOWER(TRIM(imei))=LOWER($imei) AND deleted_at IS NOT NULL",
                        ("$imei", normImei));

                    Exec(c, t, @"INSERT INTO stock_units(product_id,imei,status,warehouse_id,customer_id,employee_id,created_at,updated_at)
                        VALUES($p,$imei,'INSTALLED',NULL,$c,NULL,datetime('now'),datetime('now'))",
                        ("$p", prod.Id), ("$imei", normImei), ("$c", cust.Id));
                    unitId = N(c, t, "SELECT last_insert_rowid()");
                }
            }

            var vin = !string.IsNullOrWhiteSpace(cleanVin)
                ? cleanVin
                : (!string.IsNullOrWhiteSpace(cleanOwner) && !string.Equals(cleanOwner, cleanPlate, StringComparison.OrdinalIgnoreCase)
                    ? (string.IsNullOrWhiteSpace(cleanPhone) ? cleanOwner : $"{cleanOwner} · {cleanPhone}")
                    : (isPreDeclared ? "" : normImei));

            long? resolvedManualSeller = sellerId is > 0 ? sellerId.Value : null;
            Exec(c, t, @"INSERT INTO activations(stock_unit_id,customer_id,product_id,seller_id,plate_no,vin_no,activated_at,expires_at,is_pre_declared,status,device_type_label,agency_name,owner_name,owner_phone,notes,last_renewed_at,renewal_count,created_at,updated_at)
                VALUES($u,$c,$p,$seller,$plate,$vin,$act,$exp,$pre,$st,$dtype,$agency,$owner,$phone,$notes,'',0,datetime('now'),datetime('now'))",
                ("$u", unitId), ("$c", cust.Id), ("$p", prod.Id), ("$seller", resolvedManualSeller), ("$plate", cleanPlate), ("$vin", vin),
                ("$act", actStr), ("$exp", expStr), ("$pre", isPreDeclared ? 1 : 0), ("$st", dbStatus),
                ("$dtype", resolvedLabel), ("$agency", cust.Name), ("$owner", cleanOwner), ("$phone", cleanPhone), ("$notes", cleanNotes));
            var actId = N(c, t, "SELECT last_insert_rowid()");

            if (sellerId is > 0)
            {
                var sellerLabel = QueryTx(c, t, "SELECT code||' — '||full_name FROM v7_sellers WHERE id=$id AND deleted_at IS NULL", r => S(r, 0), ("$id", sellerId.Value)).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(sellerLabel))
                {
                    Exec(c, t, "UPDATE customers SET seller_id=$sid, source_name=$sname WHERE id=$cid AND seller_id IS NULL",
                        ("$sid", sellerId.Value), ("$sname", sellerLabel), ("$cid", cust.Id));
                }
            }

            Log(c, t, "CREATE_DEVICE", "ACTIVATION", actId,
                isPreDeclared
                    ? $"Khai báo sẵn hồ sơ xe chờ lắp ({cleanPlate}) · ĐV/KH: {cust.Name} · Dòng TB dự kiến: {resolvedLabel}"
                    : $"Thêm thiết bị IMEI {normImei} ({resolvedLabel}) · Đại lý/KH: {cust.Name} · Hạn: {actStr} -> {expStr}");
            return actId;
        });

        NotifyDevicesChanged();
        return createdId;
    }

    private static string StripDelSuffix(string rawImei)
    {
        if (string.IsNullOrWhiteSpace(rawImei)) return "";
        var idx = rawImei.IndexOf("#DEL#", StringComparison.OrdinalIgnoreCase);
        return idx >= 0 ? rawImei[..idx] : rawImei;
    }

    public string DeleteDeviceActivation(long activationId, long actorId = 0)
    {
        var effActor = actorId > 0 ? actorId : ActorId;
        if (IsMainDeveloperUser(effActor))
            return HardDeleteDeviceActivation(activationId, effActor);
        return SoftDeleteDeviceActivation(activationId, effActor);
    }

    public string SoftDeleteDeviceActivation(long activationId, long actorId = 0)
    {
        var effActor = actorId > 0 ? actorId : ActorId;
        if (!CanSoftDeleteDeviceUser(effActor))
            throw new InvalidOperationException("Chỉ tài khoản Kế toán, Quản trị (Admin) hoặc Chủ sở hữu (Owner) mới có quyền xóa mềm thiết bị.");

        var prevActor = ActorId;
        ActorId = effActor;
        using var scope = AuditRuntime.As(effActor);
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();
        try
        {
            var feedback = Tx((c, t) =>
            {
                var isMain = IsMainDeveloper(c, t, effActor);
                long? delActorParam = isMain ? null : effActor;
                var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

                var act = QueryTx(c, t, @"SELECT a.id, a.stock_unit_id, a.customer_id, a.product_id, COALESCE(a.v7_order_id,0),
                    u.imei, COALESCE(a.plate_no,''), COALESCE(NULLIF(a.agency_name,''), c.name, ''),
                    COALESCE(NULLIF(a.device_type_label,''), p.sku)
                    FROM activations a
                    JOIN stock_units u ON u.id=a.stock_unit_id
                    JOIN products p ON p.id=a.product_id
                    LEFT JOIN customers c ON c.id=a.customer_id
                    WHERE a.id=$id AND a.deleted_at IS NULL",
                    r => (Id: L(r, 0), StockUnitId: L(r, 1), CustId: L(r, 2), ProdId: L(r, 3), OrderId: L(r, 4),
                          Imei: S(r, 5), Plate: S(r, 6), CustName: S(r, 7), DevLabel: S(r, 8)),
                    ("$id", activationId)).SingleOrDefault();

                if (act.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy thiết bị đang hoạt động hoặc thiết bị đã được xóa mềm trước đó.");

                var cleanImei = StripDelSuffix(act.Imei);

                // Kiểm tra chốt số Kế toán trên các đợt gia hạn của thiết bị
                var lockedRenCnt = N(c, t, @"SELECT COUNT(*) FROM renewals r
                    LEFT JOIN invoices i ON (i.renewal_id=r.id OR (r.v7_order_id IS NOT NULL AND i.v7_order_id=r.v7_order_id)) AND i.deleted_at IS NULL
                    WHERE r.activation_id=$a AND r.deleted_at IS NULL AND (r.is_locked=1 OR COALESCE(i.is_locked,0)=1)",
                    ("$a", act.Id));
                if (!isMain && lockedRenCnt > 0)
                    throw new InvalidOperationException("Thiết bị này có đợt gia hạn / chứng từ kế toán đã chốt số khóa sổ. Vui lòng mở khóa chốt số trước khi xóa mềm.");

                var summaryParts = new List<string>();

                // Helper xóa mềm chứng từ kế toán (invoices + invoice_lines + payment_allocations + payments mồ côi)
                void SoftVoidInvoice(long invId)
                {
                    var payIds = QueryTx(c, t, "SELECT payment_id FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", r => L(r, 0), ("$i", invId));
                    Exec(c, t, "UPDATE payment_allocations SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                        ("$now", nowIso), ("$actor", delActorParam), ("$i", invId));
                    foreach (var pid in payIds.Distinct())
                    {
                        if (N(c, t, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p AND deleted_at IS NULL", ("$p", pid)) == 0)
                        {
                            Exec(c, t, "UPDATE payments SET deleted_at=$now, deleted_by=$actor WHERE id=$p AND deleted_at IS NULL",
                                ("$now", nowIso), ("$actor", delActorParam), ("$p", pid));
                        }
                    }
                    Exec(c, t, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                        ("$now", nowIso), ("$actor", delActorParam), ("$i", invId));
                    Exec(c, t, "UPDATE invoices SET status='VOID', deleted_at=$now, deleted_by=$actor WHERE id=$i",
                        ("$now", nowIso), ("$actor", delActorParam), ("$i", invId));
                }

                // 1. Xóa mềm toàn bộ các đợt gia hạn (renewals), Đơn gia hạn GH7 & chứng từ công nợ gia hạn (RENEWAL invoices)
                var activeRenewals = QueryTx(c, t, "SELECT id, amount_vnd, COALESCE(v7_order_id,0) FROM renewals WHERE activation_id=$a AND deleted_at IS NULL",
                    r => (Id: L(r, 0), Amt: L(r, 1), RenOrdId: L(r, 2)), ("$a", act.Id));
                if (activeRenewals.Count > 0)
                {
                    var renInvNos = new List<string>();
                    long totalRenVnd = 0;
                    foreach (var ren in activeRenewals)
                    {
                        totalRenVnd += ren.Amt;
                        var renInvs = QueryTx(c, t, "SELECT id, invoice_no FROM invoices WHERE renewal_id=$r AND deleted_at IS NULL",
                            r => (Id: L(r, 0), No: S(r, 1)), ("$r", ren.Id));
                        foreach (var inv in renInvs)
                        {
                            if (!string.IsNullOrWhiteSpace(inv.No)) renInvNos.Add(inv.No);
                            SoftVoidInvoice(inv.Id);
                        }
                        Exec(c, t, "UPDATE renewals SET deleted_at=$now, deleted_by=$actor WHERE id=$r",
                            ("$now", nowIso), ("$actor", delActorParam), ("$r", ren.Id));

                        if (ren.RenOrdId > 0)
                        {
                            var remRenInOrd = N(c, t, "SELECT COUNT(*) FROM renewals WHERE v7_order_id=$ro AND deleted_at IS NULL", ("$ro", ren.RenOrdId));
                            if (remRenInOrd == 0)
                            {
                                var ordRenInvs = QueryTx(c, t, "SELECT id, invoice_no FROM invoices WHERE v7_order_id=$ro AND deleted_at IS NULL",
                                    r => (Id: L(r, 0), No: S(r, 1)), ("$ro", ren.RenOrdId));
                                foreach (var inv in ordRenInvs)
                                {
                                    if (!string.IsNullOrWhiteSpace(inv.No)) renInvNos.Add(inv.No);
                                    SoftVoidInvoice(inv.Id);
                                }
                                Exec(c, t, "UPDATE v7_order_lines SET renewal_id=NULL, activation_id=NULL, stock_unit_id=NULL, deleted_at=$now, deleted_by=$actor WHERE order_id=$ro AND deleted_at IS NULL",
                                    ("$now", nowIso), ("$actor", delActorParam), ("$ro", ren.RenOrdId));
                                Exec(c, t, "UPDATE v7_orders SET status='CANCELLED', deleted_at=$now, deleted_by=$actor WHERE id=$ro",
                                    ("$now", nowIso), ("$actor", delActorParam), ("$ro", ren.RenOrdId));
                            }
                            else
                            {
                                Exec(c, t, "UPDATE v7_order_lines SET renewal_id=NULL, activation_id=NULL, stock_unit_id=NULL, deleted_at=$now, deleted_by=$actor WHERE order_id=$ro AND (renewal_id=$r OR activation_id=$a) AND deleted_at IS NULL",
                                    ("$now", nowIso), ("$actor", delActorParam), ("$ro", ren.RenOrdId), ("$r", ren.Id), ("$a", act.Id));
                                RecalculateV7OrderHeaderFromLines(c, t, ren.RenOrdId);
                                if (ren.Amt > 0)
                                {
                                    var grpInv = QueryTx(c, t, "SELECT id, invoice_no, amount_vnd FROM invoices WHERE v7_order_id=$ro AND invoice_type='RENEWAL' AND deleted_at IS NULL AND is_locked=0 ORDER BY id DESC LIMIT 1",
                                        r => (Id: L(r, 0), No: S(r, 1), Amt: L(r, 2)), ("$ro", ren.RenOrdId)).FirstOrDefault();
                                    if (grpInv.Id > 0)
                                    {
                                        var nextAmt = Math.Max(0, grpInv.Amt - ren.Amt);
                                        if (nextAmt == 0) SoftVoidInvoice(grpInv.Id);
                                        else
                                        {
                                            var paidAmt = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", grpInv.Id));
                                            var nextSt = paidAmt >= nextAmt ? "PAID" : (paidAmt > 0 ? "PARTIAL" : "OPEN");
                                            Exec(c, t, "UPDATE invoices SET amount_vnd=$amt, status=$st WHERE id=$i", ("$amt", nextAmt), ("$st", nextSt), ("$i", grpInv.Id));
                                            var gil = QueryTx(c, t, "SELECT id, quantity FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL ORDER BY id DESC LIMIT 1",
                                                r => (Id: L(r, 0), Qty: L(r, 1)), ("$i", grpInv.Id)).FirstOrDefault();
                                            if (gil.Id > 0)
                                            {
                                                if (gil.Qty > 1) Exec(c, t, "UPDATE invoice_lines SET quantity=quantity-1 WHERE id=$id", ("$id", gil.Id));
                                                else Exec(c, t, "UPDATE invoice_lines SET unit_price_vnd=$amt WHERE id=$id", ("$amt", nextAmt), ("$id", gil.Id));
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                    var invSeg = renInvNos.Count > 0 ? $" [{string.Join(", ", renInvNos.Distinct())}]" : "";
                    summaryParts.Add($"Đã loại bỏ {activeRenewals.Count} đợt gia hạn ({totalRenVnd:N0} ₫){invSeg}");
                }

                // 2. Xử lý đơn hàng lắp đặt & chứng từ công nợ bán hàng / kỹ thuật (SALE / SERVICE) nếu thiết bị sinh từ đơn hàng
                if (act.OrderId > 0)
                {
                    var ordInfo = QueryTx(c, t, "SELECT id, code, quantity, status FROM v7_orders WHERE id=$o AND deleted_at IS NULL",
                        r => (Id: L(r, 0), Code: S(r, 1), Qty: L(r, 2), Status: S(r, 3)), ("$o", act.OrderId)).SingleOrDefault();
                    if (ordInfo.Id > 0)
                    {
                        var otherActiveActs = N(c, t, "SELECT COUNT(*) FROM activations WHERE v7_order_id=$o AND id<>$a AND deleted_at IS NULL",
                            ("$o", ordInfo.Id), ("$a", act.Id));

                        if (otherActiveActs == 0 && ordInfo.Qty <= 1)
                        {
                            var lockedOrdInv = N(c, t, "SELECT COUNT(*) FROM invoices WHERE v7_order_id=$o AND deleted_at IS NULL AND is_locked=1", ("$o", ordInfo.Id));
                            if (!isMain && lockedOrdInv > 0)
                                throw new InvalidOperationException($"Đơn hàng {ordInfo.Code} gắn với thiết bị này có chứng từ kế toán đã chốt số khóa sổ. Vui lòng mở khóa trước khi xóa mềm.");

                            var ordInvs = QueryTx(c, t, "SELECT id, invoice_no, amount_vnd FROM invoices WHERE v7_order_id=$o AND deleted_at IS NULL",
                                r => (Id: L(r, 0), No: S(r, 1), Amt: L(r, 2)), ("$o", ordInfo.Id));
                            var ordInvNos = new List<string>();
                            foreach (var inv in ordInvs)
                            {
                                if (!string.IsNullOrWhiteSpace(inv.No)) ordInvNos.Add($"{inv.No} ({inv.Amt:N0} ₫)");
                                SoftVoidInvoice(inv.Id);
                            }

                            Exec(c, t, "UPDATE v7_stock_effects SET deleted_at=$now, deleted_by=$actor WHERE order_id=$o AND deleted_at IS NULL",
                                ("$now", nowIso), ("$actor", delActorParam), ("$o", ordInfo.Id));
                            Exec(c, t, "UPDATE v7_order_lines SET imei=NULL, stock_unit_id=NULL, activation_id=NULL, deleted_at=$now, deleted_by=$actor WHERE order_id=$o AND deleted_at IS NULL",
                                ("$now", nowIso), ("$actor", delActorParam), ("$o", ordInfo.Id));
                            Exec(c, t, "UPDATE v7_orders SET status='CANCELLED', imei=NULL, deleted_at=$now, deleted_by=$actor WHERE id=$o",
                                ("$now", nowIso), ("$actor", delActorParam), ("$o", ordInfo.Id));

                            summaryParts.Add($"Hủy đơn {ordInfo.Code}" + (ordInvNos.Count > 0 ? $" & chứng từ công nợ [{string.Join(", ", ordInvNos)}]" : ""));
                        }
                        else
                        {
                            // Đơn nhiều thiết bị: giảm trừ phần giá trị thiết bị này trên chứng từ SALE/SERVICE chưa khóa sổ
                            var matchedLine = QueryTx(c, t, @"SELECT id, unit_price_vnd, COALESCE(installer_fee_vnd,0)
                                FROM v7_order_lines
                                WHERE order_id=$o AND deleted_at IS NULL AND (stock_unit_id=$s OR LOWER(TRIM(COALESCE(imei,'')))=LOWER($imei))
                                ORDER BY id ASC LIMIT 1",
                                r => (Id: L(r, 0), Price: L(r, 1), Fee: L(r, 2)),
                                ("$o", ordInfo.Id), ("$s", act.StockUnitId), ("$imei", cleanImei)).FirstOrDefault();

                            if (matchedLine.Id > 0)
                            {
                                Exec(c, t, "UPDATE v7_order_lines SET imei=NULL, stock_unit_id=NULL, activation_id=NULL, deleted_at=$now, deleted_by=$actor WHERE id=$lid",
                                    ("$now", nowIso), ("$actor", delActorParam), ("$lid", matchedLine.Id));
                                Exec(c, t, "UPDATE v7_stock_effects SET deleted_at=$now, deleted_by=$actor WHERE stock_unit_id=$s AND deleted_at IS NULL",
                                    ("$now", nowIso), ("$actor", delActorParam), ("$s", act.StockUnitId));
                                RecalculateV7OrderHeaderFromLines(c, t, ordInfo.Id);

                                if (matchedLine.Price > 0)
                                {
                                    var saleInv = QueryTx(c, t, "SELECT id, invoice_no, amount_vnd FROM invoices WHERE v7_order_id=$o AND invoice_type='SALE' AND deleted_at IS NULL AND is_locked=0 ORDER BY id DESC LIMIT 1",
                                        r => (Id: L(r, 0), No: S(r, 1), Amt: L(r, 2)), ("$o", ordInfo.Id)).FirstOrDefault();
                                    if (saleInv.Id > 0)
                                    {
                                        var nextAmt = Math.Max(0, saleInv.Amt - matchedLine.Price);
                                        if (nextAmt == 0)
                                        {
                                            SoftVoidInvoice(saleInv.Id);
                                        }
                                        else
                                        {
                                            var paidAmt = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", saleInv.Id));
                                            var nextSt = paidAmt >= nextAmt ? "PAID" : (paidAmt > 0 ? "PARTIAL" : "OPEN");
                                            Exec(c, t, "UPDATE invoices SET amount_vnd=$amt, status=$st WHERE id=$i",
                                                ("$amt", nextAmt), ("$st", nextSt), ("$i", saleInv.Id));
                                            var il = QueryTx(c, t, "SELECT id, quantity FROM invoice_lines WHERE invoice_id=$i AND product_id=$p AND deleted_at IS NULL ORDER BY id DESC LIMIT 1",
                                                r => (Id: L(r, 0), Qty: L(r, 1)), ("$i", saleInv.Id), ("$p", act.ProdId)).FirstOrDefault();
                                            if (il.Id > 0)
                                            {
                                                if (il.Qty > 1)
                                                    Exec(c, t, "UPDATE invoice_lines SET quantity=quantity-1 WHERE id=$id", ("$id", il.Id));
                                                else
                                                    Exec(c, t, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE id=$id", ("$now", nowIso), ("$actor", delActorParam), ("$id", il.Id));
                                            }
                                        }
                                        summaryParts.Add($"Giảm trừ {matchedLine.Price:N0} ₫ trên chứng từ {saleInv.No} (Đơn {ordInfo.Code})");
                                    }
                                }

                                if (matchedLine.Fee > 0)
                                {
                                    var srvInv = QueryTx(c, t, "SELECT id, invoice_no, amount_vnd FROM invoices WHERE v7_order_id=$o AND invoice_type='SERVICE' AND deleted_at IS NULL AND is_locked=0 ORDER BY id DESC LIMIT 1",
                                        r => (Id: L(r, 0), No: S(r, 1), Amt: L(r, 2)), ("$o", ordInfo.Id)).FirstOrDefault();
                                    if (srvInv.Id > 0)
                                    {
                                        var nextFee = Math.Max(0, srvInv.Amt - matchedLine.Fee);
                                        if (nextFee == 0)
                                        {
                                            SoftVoidInvoice(srvInv.Id);
                                        }
                                        else
                                        {
                                            var paidFee = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", srvInv.Id));
                                            var nextSrvSt = paidFee >= nextFee ? "PAID" : (paidFee > 0 ? "PARTIAL" : "OPEN");
                                            Exec(c, t, "UPDATE invoices SET amount_vnd=$amt, status=$st WHERE id=$i",
                                                ("$amt", nextFee), ("$st", nextSrvSt), ("$i", srvInv.Id));
                                            Exec(c, t, "UPDATE invoice_lines SET unit_price_vnd=$amt WHERE invoice_id=$i AND deleted_at IS NULL",
                                                ("$amt", nextFee), ("$i", srvInv.Id));
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                // 3. Xử lý tồn kho IMEI (stock_units): nếu là thiết bị kho (trừ tồn kho hoặc có phiếu nhập/NCC) thì hoàn trả IN_STOCK và tách bản ghi lưu vết riêng
                var isPreDeclaredUnit = cleanImei.StartsWith("CHO-LAP-", StringComparison.OrdinalIgnoreCase);
                var orderWasNoDeduct = act.OrderId > 0 && N(c, t, "SELECT CASE WHEN COALESCE(deduct_stock,1)=0 THEN 1 ELSE 0 END FROM v7_orders WHERE id=$o", ("$o", act.OrderId)) == 1;
                var receiveWh = isPreDeclaredUnit || orderWasNoDeduct ? 0 : N(c, t, @"SELECT COALESCE(
                    (SELECT COALESCE(tx.warehouse_id, (SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 0)
                     FROM inventory_transaction_lines l
                     JOIN inventory_transactions tx ON tx.id=l.transaction_id
                     WHERE l.stock_unit_id=$s AND tx.movement_type='RECEIVE' AND l.deleted_at IS NULL AND tx.deleted_at IS NULL
                     ORDER BY l.id DESC LIMIT 1),
                    (SELECT COALESCE(warehouse_id, (SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 0)
                     FROM v7_orders WHERE id=$o AND COALESCE(deduct_stock,1)=1),
                    CASE WHEN (SELECT supplier_id FROM stock_units WHERE id=$s) IS NOT NULL
                         THEN (SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1)
                         ELSE 0 END,
                    0)", ("$s", act.StockUnitId), ("$o", act.OrderId));

                if (receiveWh > 0)
                {
                    Exec(c, t, @"UPDATE inventory_transaction_lines SET deleted_at=$now, deleted_by=$actor
                        WHERE stock_unit_id=$s AND deleted_at IS NULL
                          AND transaction_id IN (SELECT id FROM inventory_transactions WHERE movement_type='SALE_OUT')",
                        ("$now", nowIso), ("$actor", delActorParam), ("$s", act.StockUnitId));

                    // Tạo bản ghi stock_units lưu vết đã xóa để giải phóng stock_unit_id thật về lại tồn kho IN_STOCK (kể cả trên v7_stock_effects UNIQUE)
                    Exec(c, t, @"INSERT INTO stock_units(product_id,imei,status,warehouse_id,customer_id,employee_id,created_at,updated_at,deleted_at,deleted_by)
                        VALUES($p,$imei,'INSTALLED',NULL,$c,NULL,datetime('now'),datetime('now'),$now,$actor)",
                        ("$p", act.ProdId), ("$imei", $"{cleanImei}#DEL#{act.Id}"), ("$c", act.CustId), ("$now", nowIso), ("$actor", delActorParam));
                    var archiveUnitId = N(c, t, "SELECT last_insert_rowid()");

                    Exec(c, t, "UPDATE activations SET stock_unit_id=$arch WHERE id=$a", ("$arch", archiveUnitId), ("$a", act.Id));
                    Exec(c, t, "UPDATE v7_stock_effects SET stock_unit_id=$arch, deleted_at=COALESCE(deleted_at,$now), deleted_by=COALESCE(deleted_by,$actor) WHERE stock_unit_id=$s",
                        ("$arch", archiveUnitId), ("$now", nowIso), ("$actor", delActorParam), ("$s", act.StockUnitId));
                    Exec(c, t, @"UPDATE stock_units
                        SET imei=$imei, status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, deleted_at=NULL, updated_at=datetime('now')
                        WHERE id=$s",
                        ("$imei", cleanImei), ("$w", receiveWh), ("$s", act.StockUnitId));
                    summaryParts.Add("Hoàn IMEI về lại tồn kho khả dụng");
                }
                else
                {
                    Exec(c, t, "UPDATE v7_stock_effects SET deleted_at=COALESCE(deleted_at,$now), deleted_by=COALESCE(deleted_by,$actor) WHERE stock_unit_id=$s",
                        ("$now", nowIso), ("$actor", delActorParam), ("$s", act.StockUnitId));
                    Exec(c, t, "UPDATE stock_units SET imei=$delImei, deleted_at=$now, deleted_by=$actor WHERE id=$s",
                        ("$delImei", $"{cleanImei}#DEL#{act.Id}"), ("$now", nowIso), ("$actor", delActorParam), ("$s", act.StockUnitId));
                }

                var finalSummary = summaryParts.Count > 0
                    ? string.Join("; ", summaryParts)
                    : "Không có chứng từ công nợ / gia hạn phát sinh phía sau";

                Exec(c, t, @"UPDATE activations
                    SET status='DISABLED', deleted_at=$now, deleted_by=$actor, deleted_summary=$sum, updated_at=datetime('now')
                    WHERE id=$id",
                    ("$now", nowIso), ("$actor", delActorParam), ("$sum", finalSummary), ("$id", act.Id));

                // 4. Đồng bộ lại chứng từ Hoa hồng Seller chưa khóa sổ
                SyncUnlockedSellerCommissionInvoices(c, t);

                Log(c, t, "SOFT_DELETE_DEVICE", "ACTIVATION", act.Id,
                    $"Xóa mềm thiết bị IMEI {cleanImei} ({act.DevLabel} · Biển số: {(string.IsNullOrWhiteSpace(act.Plate) ? "—" : act.Plate)} · KH: {act.CustName}) — {finalSummary}");

                return $"Đã xóa mềm thiết bị {cleanImei} ({act.DevLabel}) và lưu vết vào Lịch sử thiết bị đã xóa mềm bên dưới ({finalSummary}).";
            });

            NotifyDevicesChanged();
            return feedback;
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public string HardDeleteDeviceActivation(long activationId, long actorId = 0)
    {
        var effActor = actorId > 0 ? actorId : ActorId;
        if (!IsMainDeveloperUser(effActor))
            throw new InvalidOperationException("Chức năng Xóa cứng chỉ dành riêng cho tài khoản quản trị cấp cao (Main).");

        var prevActor = ActorId;
        ActorId = effActor;
        using var scope = AuditRuntime.As(effActor);
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();
        try
        {
            var feedback = Tx((c, t) =>
            {
                var act = QueryTx(c, t, @"SELECT a.id, a.stock_unit_id, a.customer_id, a.product_id, COALESCE(a.v7_order_id,0),
                    u.imei, COALESCE(a.plate_no,''), COALESCE(NULLIF(a.device_type_label,''), p.sku)
                    FROM activations a
                    JOIN stock_units u ON u.id=a.stock_unit_id
                    JOIN products p ON p.id=a.product_id
                    WHERE a.id=$id",
                    r => (Id: L(r, 0), StockUnitId: L(r, 1), CustId: L(r, 2), ProdId: L(r, 3), OrderId: L(r, 4),
                          Imei: S(r, 5), Plate: S(r, 6), DevLabel: S(r, 7)),
                    ("$id", activationId)).SingleOrDefault();

                if (act.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy bản ghi thiết bị để xóa cứng.");

                var cleanImei = StripDelSuffix(act.Imei);
                var isArchiveUnit = act.Imei.Contains("#DEL#", StringComparison.OrdinalIgnoreCase);

                void HardDeleteInvoice(long invId)
                {
                    var payIds = QueryTx(c, t, "SELECT payment_id FROM payment_allocations WHERE invoice_id=$i", r => L(r, 0), ("$i", invId));
                    Exec(c, t, "DELETE FROM payment_allocations WHERE invoice_id=$i", ("$i", invId));
                    foreach (var pid in payIds.Distinct())
                    {
                        if (N(c, t, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p", ("$p", pid)) == 0)
                            Exec(c, t, "DELETE FROM payments WHERE id=$p", ("$p", pid));
                    }
                    Exec(c, t, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", invId));
                    Exec(c, t, "DELETE FROM invoices WHERE id=$i", ("$i", invId));
                }

                // 1. Xóa cứng toàn bộ lịch sử gia hạn (renewals), Đơn gia hạn GH7 & chứng từ RENEWAL
                var renRows = QueryTx(c, t, "SELECT id, amount_vnd, COALESCE(v7_order_id,0), deleted_at FROM renewals WHERE activation_id=$a",
                    r => (Id: L(r, 0), Amt: L(r, 1), RenOrdId: L(r, 2), DelAt: S(r, 3)), ("$a", act.Id));
                int removedRenCount = renRows.Count;
                foreach (var ren in renRows)
                {
                    var renInvIds = QueryTx(c, t, "SELECT id FROM invoices WHERE renewal_id=$r", r => L(r, 0), ("$r", ren.Id));
                    foreach (var invId in renInvIds)
                        HardDeleteInvoice(invId);
                    Exec(c, t, "UPDATE v7_order_lines SET renewal_id=NULL, activation_id=NULL WHERE renewal_id=$r OR activation_id=$a", ("$r", ren.Id), ("$a", act.Id));
                    Exec(c, t, "DELETE FROM renewals WHERE id=$r", ("$r", ren.Id));

                    if (ren.RenOrdId > 0 && N(c, t, "SELECT COUNT(*) FROM v7_orders WHERE id=$ro", ("$ro", ren.RenOrdId)) > 0)
                    {
                        var remRenInOrd = N(c, t, "SELECT COUNT(*) FROM renewals WHERE v7_order_id=$ro", ("$ro", ren.RenOrdId));
                        if (remRenInOrd == 0)
                        {
                            var ordRenInvIds = QueryTx(c, t, "SELECT id FROM invoices WHERE v7_order_id=$ro", r => L(r, 0), ("$ro", ren.RenOrdId));
                            foreach (var invId in ordRenInvIds) HardDeleteInvoice(invId);
                            Exec(c, t, "UPDATE v7_orders SET status='CANCELLED' WHERE id=$ro AND status='COMPLETED'", ("$ro", ren.RenOrdId));
                            Exec(c, t, "DELETE FROM v7_order_events WHERE order_id=$ro", ("$ro", ren.RenOrdId));
                            Exec(c, t, "DELETE FROM v7_order_lines WHERE order_id=$ro", ("$ro", ren.RenOrdId));
                            Exec(c, t, "DELETE FROM v7_orders WHERE id=$ro", ("$ro", ren.RenOrdId));
                        }
                        else
                        {
                            if (string.IsNullOrWhiteSpace(ren.DelAt) && ren.Amt > 0)
                            {
                                var grpInv = QueryTx(c, t, "SELECT id, amount_vnd FROM invoices WHERE v7_order_id=$ro AND invoice_type='RENEWAL' ORDER BY id DESC LIMIT 1",
                                    r => (Id: L(r, 0), Amt: L(r, 1)), ("$ro", ren.RenOrdId)).FirstOrDefault();
                                if (grpInv.Id > 0)
                                {
                                    var nextAmt = Math.Max(0, grpInv.Amt - ren.Amt);
                                    if (nextAmt == 0) HardDeleteInvoice(grpInv.Id);
                                    else
                                    {
                                        var paidAmt = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", grpInv.Id));
                                        var nextSt = paidAmt >= nextAmt ? "PAID" : (paidAmt > 0 ? "PARTIAL" : "OPEN");
                                        Exec(c, t, "UPDATE invoices SET amount_vnd=$amt, status=$st WHERE id=$i", ("$amt", nextAmt), ("$st", nextSt), ("$i", grpInv.Id));
                                        var gil = QueryTx(c, t, "SELECT id, quantity FROM invoice_lines WHERE invoice_id=$i ORDER BY id DESC LIMIT 1",
                                            r => (Id: L(r, 0), Qty: L(r, 1)), ("$i", grpInv.Id)).FirstOrDefault();
                                        if (gil.Id > 0)
                                        {
                                            if (gil.Qty > 1) Exec(c, t, "UPDATE invoice_lines SET quantity=quantity-1 WHERE id=$id", ("$id", gil.Id));
                                            else Exec(c, t, "UPDATE invoice_lines SET unit_price_vnd=$amt WHERE id=$id", ("$amt", nextAmt), ("$id", gil.Id));
                                        }
                                    }
                                }
                            }
                            Exec(c, t, "DELETE FROM v7_order_lines WHERE order_id=$ro AND LOWER(TRIM(COALESCE(imei,'')))=LOWER($imei)", ("$ro", ren.RenOrdId), ("$imei", cleanImei));
                            RecalculateV7OrderHeaderFromLines(c, t, ren.RenOrdId);
                        }
                    }
                }

                // 2. Xóa cứng bản ghi kích hoạt & bảo hành gắn với stock_unit_id này (trước khi xử lý đơn hàng / tồn kho)
                Exec(c, t, "DELETE FROM warranty_events WHERE case_id IN (SELECT id FROM warranty_cases WHERE stock_unit_id=$s)", ("$s", act.StockUnitId));
                Exec(c, t, "DELETE FROM warranty_cases WHERE stock_unit_id=$s", ("$s", act.StockUnitId));
                Exec(c, t, "DELETE FROM v7_stock_effects WHERE stock_unit_id=$s", ("$s", act.StockUnitId));
                Exec(c, t, "UPDATE v7_order_lines SET stock_unit_id=NULL, activation_id=NULL WHERE stock_unit_id=$s OR activation_id=$a", ("$s", act.StockUnitId), ("$a", act.Id));
                Exec(c, t, "DELETE FROM activations WHERE id=$id", ("$id", act.Id));

                // 3. Xóa cứng luồng đơn hàng & công nợ kế toán (v7_orders, SALE, SERVICE) nếu có
                bool removedOrder = false;
                if (act.OrderId > 0)
                {
                    var ordExists = N(c, t, "SELECT COUNT(*) FROM v7_orders WHERE id=$o", ("$o", act.OrderId)) > 0;
                    if (ordExists)
                    {
                        var remainingActs = N(c, t, "SELECT COUNT(*) FROM activations WHERE v7_order_id=$o", ("$o", act.OrderId));
                        var ordQty = N(c, t, "SELECT COALESCE((SELECT quantity FROM v7_orders WHERE id=$o), 1)", ("$o", act.OrderId));
                        if (remainingActs == 0 && ordQty <= 1)
                        {
                            Exec(c, t, "DELETE FROM v7_stock_effects WHERE order_id=$o", ("$o", act.OrderId));
                            Exec(c, t, "UPDATE v7_orders SET status='CANCELLED' WHERE id=$o AND status='COMPLETED'", ("$o", act.OrderId));
                            Exec(c, t, "UPDATE v7_order_lines SET stock_unit_id=NULL WHERE order_id=$o", ("$o", act.OrderId));

                            var ordInvIds = QueryTx(c, t, "SELECT id FROM invoices WHERE v7_order_id=$o", r => L(r, 0), ("$o", act.OrderId));
                            foreach (var invId in ordInvIds)
                                HardDeleteInvoice(invId);

                            Exec(c, t, "DELETE FROM v7_order_events WHERE order_id=$o", ("$o", act.OrderId));
                            Exec(c, t, "DELETE FROM v7_order_lines WHERE order_id=$o", ("$o", act.OrderId));
                            Exec(c, t, "DELETE FROM v7_orders WHERE id=$o", ("$o", act.OrderId));
                            removedOrder = true;
                        }
                        else
                        {
                            var matchedLine = QueryTx(c, t, @"SELECT id, unit_price_vnd, COALESCE(installer_fee_vnd,0), deleted_at
                                FROM v7_order_lines
                                WHERE order_id=$o AND LOWER(TRIM(COALESCE(imei,'')))=LOWER($imei)
                                ORDER BY id ASC LIMIT 1",
                                r => (Id: L(r, 0), Price: L(r, 1), Fee: L(r, 2), DelAt: S(r, 3)),
                                ("$o", act.OrderId), ("$imei", cleanImei)).FirstOrDefault();

                            if (matchedLine.Id > 0)
                            {
                                // Chỉ giảm trừ hóa đơn nếu dòng này chưa từng được giảm trừ lúc xóa mềm
                                if (string.IsNullOrWhiteSpace(matchedLine.DelAt) && matchedLine.Price > 0)
                                {
                                    var saleInv = QueryTx(c, t, "SELECT id, amount_vnd FROM invoices WHERE v7_order_id=$o AND invoice_type='SALE' ORDER BY id DESC LIMIT 1",
                                        r => (Id: L(r, 0), Amt: L(r, 1)), ("$o", act.OrderId)).FirstOrDefault();
                                    if (saleInv.Id > 0)
                                    {
                                        var nextAmt = Math.Max(0, saleInv.Amt - matchedLine.Price);
                                        if (nextAmt == 0)
                                        {
                                            HardDeleteInvoice(saleInv.Id);
                                        }
                                        else
                                        {
                                            var paidAmt = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", saleInv.Id));
                                            var nextSt = paidAmt >= nextAmt ? "PAID" : (paidAmt > 0 ? "PARTIAL" : "OPEN");
                                            Exec(c, t, "UPDATE invoices SET amount_vnd=$amt, status=$st WHERE id=$i", ("$amt", nextAmt), ("$st", nextSt), ("$i", saleInv.Id));
                                            var il = QueryTx(c, t, "SELECT id, quantity FROM invoice_lines WHERE invoice_id=$i AND product_id=$p ORDER BY id DESC LIMIT 1",
                                                r => (Id: L(r, 0), Qty: L(r, 1)), ("$i", saleInv.Id), ("$p", act.ProdId)).FirstOrDefault();
                                            if (il.Id > 0)
                                            {
                                                if (il.Qty > 1) Exec(c, t, "UPDATE invoice_lines SET quantity=quantity-1 WHERE id=$id", ("$id", il.Id));
                                                else Exec(c, t, "DELETE FROM invoice_lines WHERE id=$id", ("$id", il.Id));
                                            }
                                        }
                                    }
                                }
                                if (string.IsNullOrWhiteSpace(matchedLine.DelAt) && matchedLine.Fee > 0)
                                {
                                    var srvInv = QueryTx(c, t, "SELECT id, amount_vnd FROM invoices WHERE v7_order_id=$o AND invoice_type='SERVICE' ORDER BY id DESC LIMIT 1",
                                        r => (Id: L(r, 0), Amt: L(r, 1)), ("$o", act.OrderId)).FirstOrDefault();
                                    if (srvInv.Id > 0)
                                    {
                                        var nextFee = Math.Max(0, srvInv.Amt - matchedLine.Fee);
                                        if (nextFee == 0) HardDeleteInvoice(srvInv.Id);
                                        else
                                        {
                                            var paidFee = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", srvInv.Id));
                                            var nextSrvSt = paidFee >= nextFee ? "PAID" : (paidFee > 0 ? "PARTIAL" : "OPEN");
                                            Exec(c, t, "UPDATE invoices SET amount_vnd=$amt, status=$st WHERE id=$i", ("$amt", nextFee), ("$st", nextSrvSt), ("$i", srvInv.Id));
                                            Exec(c, t, "UPDATE invoice_lines SET unit_price_vnd=$amt WHERE invoice_id=$i", ("$amt", nextFee), ("$i", srvInv.Id));
                                        }
                                    }
                                }
                                Exec(c, t, "DELETE FROM v7_order_lines WHERE id=$id", ("$id", matchedLine.Id));
                                RecalculateV7OrderHeaderFromLines(c, t, act.OrderId);
                            }
                        }
                    }
                }

                // 4. Hoàn tác phiếu SALE_OUT & dọn dẹp stock_units
                var saleOutLines = QueryTx(c, t, @"SELECT l.id, tx.id
                    FROM inventory_transaction_lines l
                    JOIN inventory_transactions tx ON tx.id=l.transaction_id
                    WHERE l.stock_unit_id=$s AND tx.movement_type='SALE_OUT'",
                    r => (LineId: L(r, 0), TxId: L(r, 1)), ("$s", act.StockUnitId));
                foreach (var sl in saleOutLines)
                    Exec(c, t, "DELETE FROM inventory_transaction_lines WHERE id=$id", ("$id", sl.LineId));
                foreach (var txId in saleOutLines.Select(x => x.TxId).Distinct())
                {
                    if (N(c, t, "SELECT COUNT(*) FROM inventory_transaction_lines WHERE transaction_id=$t", ("$t", txId)) == 0)
                        Exec(c, t, "DELETE FROM inventory_transactions WHERE id=$t AND movement_type='SALE_OUT'", ("$t", txId));
                }

                var isPreDeclaredUnit = cleanImei.StartsWith("CHO-LAP-", StringComparison.OrdinalIgnoreCase);
                var receiveWh = (!isArchiveUnit && !isPreDeclaredUnit) ? N(c, t, @"SELECT COALESCE(
                    (SELECT COALESCE(tx.warehouse_id, (SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 0)
                     FROM inventory_transaction_lines l
                     JOIN inventory_transactions tx ON tx.id=l.transaction_id
                     WHERE l.stock_unit_id=$s AND tx.movement_type='RECEIVE'
                     ORDER BY l.id DESC LIMIT 1),
                    CASE WHEN (SELECT supplier_id FROM stock_units WHERE id=$s) IS NOT NULL
                         THEN (SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1)
                         ELSE 0 END,
                    0)", ("$s", act.StockUnitId)) : 0;

                if (receiveWh > 0 && N(c, t, "SELECT COUNT(*) FROM stock_units WHERE LOWER(TRIM(imei))=LOWER($imei) AND id<>$s AND deleted_at IS NULL", ("$imei", cleanImei), ("$s", act.StockUnitId)) == 0)
                {
                    Exec(c, t, @"UPDATE stock_units
                        SET imei=$imei, status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, deleted_at=NULL, deleted_by=NULL, updated_at=datetime('now')
                        WHERE id=$s",
                        ("$imei", cleanImei), ("$w", receiveWh), ("$s", act.StockUnitId));
                }
                else if (N(c, t, "SELECT COUNT(*) FROM inventory_transaction_lines WHERE stock_unit_id=$s", ("$s", act.StockUnitId)) == 0 &&
                         N(c, t, "SELECT COUNT(*) FROM activations WHERE stock_unit_id=$s", ("$s", act.StockUnitId)) == 0)
                {
                    Exec(c, t, "DELETE FROM stock_units WHERE id=$s", ("$s", act.StockUnitId));
                }

                // 5. Đồng bộ lại chứng từ Hoa hồng Seller chưa khóa sổ
                SyncUnlockedSellerCommissionInvoices(c, t);

                return $"Đã xóa cứng vĩnh viễn thiết bị {cleanImei} ({act.DevLabel})"
                    + (removedRenCount > 0 ? $", {removedRenCount} đợt gia hạn & công nợ liên quan" : "")
                    + (removedOrder ? ", cùng đơn hàng & chứng từ kế toán liên quan." : ".");
            });

            NotifyDevicesChanged();
            return feedback;
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public List<DeletedDeviceVm> DeletedDevices()
    {
        using var c = Open();
        return Query(c, @"SELECT a.id, u.imei, p.sku,
            COALESCE(NULLIF(a.device_type_label,''),
              CASE WHEN p.sku='SP000001' THEN 'XANHGPS'
                   WHEN p.sku IN ('DX00002','SP000019') THEN 'NASAGPS'
                   WHEN p.sku='SP000005' THEN 'TDCGPS'
                   WHEN p.sku='SP000012' THEN 'AICAM'
                   WHEN p.sku='SP000006' THEN 'mGPS'
                   ELSE p.sku END),
            COALESCE(a.plate_no,''),
            COALESCE(NULLIF(a.agency_name,''), c.name, '—'),
            COALESCE(a.owner_name,''),
            COALESCE(a.owner_phone,''),
            COALESCE(a.activated_at,''),
            COALESCE(a.expires_at,''),
            COALESCE(a.deleted_at,''),
            CASE
              WHEN du.id IS NULL OR LOWER(COALESCE(du.username,''))='vanlt_it' THEN 'Hệ thống / Quản trị'
              ELSE du.display_name || ' (' || du.username || ')'
            END,
            COALESCE(NULLIF(a.deleted_summary,''), 'Không có chứng từ công nợ / gia hạn phát sinh phía sau')
            FROM activations a
            JOIN stock_units u ON u.id=a.stock_unit_id
            JOIN products p ON p.id=a.product_id
            LEFT JOIN customers c ON c.id=a.customer_id
            LEFT JOIN app_users du ON du.id=a.deleted_by
            WHERE a.deleted_at IS NOT NULL
            ORDER BY a.deleted_at DESC, a.id DESC",
            r => new DeletedDeviceVm(
                L(r, 0),
                StripDelSuffix(S(r, 1)),
                S(r, 2),
                S(r, 3),
                S(r, 4),
                S(r, 5),
                S(r, 6),
                S(r, 7),
                S(r, 8),
                S(r, 9),
                VnDateTimeHelper.FormatDisplay(S(r, 10), false),
                S(r, 11),
                S(r, 12)));
    }

    public List<RenewalVm> Renewals()
    {
        using var c = Open();
        return Query(c, @"SELECT r.id,u.imei,r.source_type,r.renewed_at,r.new_expiry,r.amount_vnd,r.payment_method,
          r.seller_id,
          COALESCE(sl.code||' — '||sl.full_name, NULLIF(r.seller_name,''), '—'),
          COALESCE(c.name,''),
          COALESCE(a.plate_no,''),
          r.activation_id,
          r.previous_expiry,
          CASE WHEN r.is_locked=1 OR COALESCE(inv.is_locked,0)=1 THEN 1 ELSE 0 END,
          COALESCE(r.locked_at, inv.locked_at, ''),
          COALESCE(inv.invoice_no, ''),
          inv.id,
          COALESCE(NULLIF(a.device_type_label,''), CASE WHEN p.sku='SP000001' THEN 'XANHGPS' WHEN p.sku='DX00002' THEN 'NASA-4G-21000' WHEN p.sku='DX00003' THEN 'TG2000' ELSE p.name END, ''),
          COALESCE(p.sku, ''),
          COALESCE(ro.code, ''),
          r.v7_order_id,
          COALESCE(r.duration_months, 12),
          COALESCE(NULLIF(ro.notes,''), inv.notes, '')
          FROM renewals r
          JOIN activations a ON a.id=r.activation_id
          JOIN stock_units u ON u.id=a.stock_unit_id
          JOIN products p ON p.id=a.product_id
          LEFT JOIN v7_orders ro ON ro.id=r.v7_order_id AND ro.deleted_at IS NULL
          LEFT JOIN invoices inv ON inv.id=(SELECT i2.id FROM invoices i2 WHERE i2.renewal_id=r.id AND i2.deleted_at IS NULL AND i2.status<>'VOID' ORDER BY i2.id DESC LIMIT 1)
          LEFT JOIN customers c ON c.id=COALESCE(r.customer_id, inv.customer_id, a.customer_id)
          LEFT JOIN v7_sellers sl ON sl.id=r.seller_id
          WHERE r.deleted_at IS NULL AND a.deleted_at IS NULL
          ORDER BY r.id DESC",
          r => new RenewalVm(
              L(r,0), S(r,1), S(r,2), S(r,3), S(r,4), L(r,5), S(r,6),
              r.IsDBNull(7) ? null : L(r,7), S(r,8), S(r,9), S(r,10),
              L(r,11), S(r,12), L(r,13) == 1, S(r,14), S(r,15), r.IsDBNull(16) ? null : L(r,16),
              S(r,17), S(r,18), S(r,19), r.IsDBNull(20) ? null : L(r,20), (int)L(r,21), S(r,22)));
    }

    public void Renew(
        long activationId,
        string source,
        string paymentMethod,
        long? sellerId = null,
        string? sellerName = null,
        long? customPriceVnd = null,
        string? customRenewedAt = null,
        string? customNewExpiry = null,
        long? targetCustomerId = null,
        string? newPlateNo = null,
        string? newOwnerName = null,
        string? newOwnerPhone = null,
        long actorId = 0,
        long? customSupplierCostVnd = null,
        long? supplierIdOverride = null,
        bool recordSupplierDebt = true)
    {
        if (!(new[]{"TNM","NCC","HTX","B2C"}).Contains(source) || !(new[]{"CASH","DEBT"}).Contains(paymentMethod))
            throw new InvalidOperationException("Nguồn gia hạn / hình thức thanh toán không hợp lệ.");
        string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"];

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        if (effActor > 0) ActorId = effActor;
        using var scope = effActor > 0 ? AuditRuntime.As(effActor) : null;
        try
        {
            Tx((c,t) => {
                var device = QueryTx(c,t,@"SELECT a.expires_at,a.customer_id,c.name,a.stock_unit_id,a.product_id,p.renewal_fee_vnd,
                    COALESCE(a.seller_id, o.seller_record_id, c.seller_id, 0),
                    COALESCE(sl.code||' — '||sl.full_name, NULLIF(o.sale_source,''), NULLIF(c.source_name,''), ''),
                    u.imei,
                    COALESCE(a.plate_no,''),
                    COALESCE(NULLIF(a.device_type_label,''), CASE WHEN p.sku='SP000001' THEN 'XANHGPS' WHEN p.sku='DX00002' THEN 'NASA-4G-21000' WHEN p.sku='DX00003' THEN 'TG2000' ELSE p.name END, p.sku)
                 FROM activations a
                 JOIN stock_units u ON u.id=a.stock_unit_id
                 JOIN products p ON p.id=a.product_id
                 JOIN customers c ON c.id=a.customer_id
                 LEFT JOIN v7_orders o ON o.id=a.v7_order_id
                 LEFT JOIN v7_sellers sl ON sl.id=COALESCE(a.seller_id, o.seller_record_id, c.seller_id)
                 WHERE a.id=$id AND a.deleted_at IS NULL",
                 r => (Expires:S(r,0),CustomerId:L(r,1),CustomerName:S(r,2),StockUnitId:L(r,3),ProductId:L(r,4),DefaultPrice:L(r,5),FallbackSellerId:L(r,6),FallbackSellerName:S(r,7),Imei:S(r,8),PlateNo:S(r,9),DeviceName:S(r,10)),("$id",activationId)).SingleOrDefault();
                if(device.CustomerId == 0) throw new InvalidOperationException("Không tìm thấy thiết bị kích hoạt hợp lệ để gia hạn.");

                var effCustomerId = targetCustomerId is > 0 ? targetCustomerId.Value : device.CustomerId;
                var isTransferOnRenew = effCustomerId != device.CustomerId;
                var effCustomerName = device.CustomerName;

                if (isTransferOnRenew)
                {
                    if (!CanTransferDeviceOnRenew(c, t, effActor))
                        throw new InvalidOperationException("Chỉ tài khoản Kế toán, Quản trị (Admin) hoặc Chủ sở hữu (Owner) mới được phép chuyển đổi Đại lý / HTX / Khách hàng khi gia hạn.");
                    var nextCust = QueryTx(c, t, "SELECT id, name FROM customers WHERE id=$id AND deleted_at IS NULL",
                        r => (Id: L(r, 0), Name: S(r, 1)), ("$id", effCustomerId)).SingleOrDefault();
                    if (nextCust.Id == 0)
                        throw new InvalidOperationException("Không tìm thấy Đại lý / HTX / Khách hàng mới đã chọn.");
                    effCustomerName = nextCust.Name;
                }

                long? resolvedSellerId = sellerId is > 0 ? sellerId.Value : (device.FallbackSellerId > 0 ? device.FallbackSellerId : null);
                string resolvedSellerName = (sellerName ?? "").Trim();
                if (resolvedSellerId.HasValue)
                {
                    var foundLabel = QueryTx(c,t,"SELECT code||' — '||full_name FROM v7_sellers WHERE id=$id AND deleted_at IS NULL", r => S(r,0), ("$id",resolvedSellerId.Value)).FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(foundLabel)) resolvedSellerName = foundLabel;
                }
                else if (!string.IsNullOrWhiteSpace(resolvedSellerName))
                {
                    var matchedId = N(c,t,"SELECT COALESCE((SELECT id FROM v7_sellers WHERE deleted_at IS NULL AND (code=$s OR full_name=$s OR (code||' — '||full_name)=$s OR $s LIKE '%'||code||'%' OR $s LIKE '%'||full_name||'%') LIMIT 1), 0)", ("$s",resolvedSellerName));
                    if (matchedId > 0)
                    {
                        resolvedSellerId = matchedId;
                        var foundLabel = QueryTx(c,t,"SELECT code||' — '||full_name FROM v7_sellers WHERE id=$id", r => S(r,0), ("$id",matchedId)).FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(foundLabel)) resolvedSellerName = foundLabel;
                    }
                }
                if (string.IsNullOrWhiteSpace(resolvedSellerName) && !string.IsNullOrWhiteSpace(device.FallbackSellerName))
                {
                    resolvedSellerName = device.FallbackSellerName;
                }

                var renDate = VnDateTimeHelper.TodayVn;
                if (!string.IsNullOrWhiteSpace(customRenewedAt) && DateTime.TryParseExact(customRenewedAt.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedRen))
                    renDate = parsedRen.Date;

                // Lấy giá gia hạn cố định theo phân cấp chuẩn của Đơn vị nhận gia hạn (HTX mới nếu chuyển): Nhóm con HTX -> Nhóm cha -> Giá sản phẩm khai báo gốc
                var price = customPriceVnd is >= 0
                    ? customPriceVnd.Value
                    : GroupPriceResolver.ResolveRenewalPrice(c, t, effCustomerId, device.ProductId, renDate);

                var old = DateTime.ParseExact(device.Expires,"yyyy-MM-dd",CultureInfo.InvariantCulture);
                var next = (old.Date > renDate ? old.Date : renDate).AddYears(1);
                if (!string.IsNullOrWhiteSpace(customNewExpiry) && DateTime.TryParseExact(customNewExpiry.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedNext))
                    next = parsedNext.Date;

                var renStr = renDate.ToString("yyyy-MM-dd");
                var renIssuedStr = $"{renStr} {VnDateTimeHelper.NowVn:HH:mm:ss}";
                var nextStr = next.ToString("yyyy-MM-dd");
                var effPlate = newPlateNo is not null ? newPlateNo.Trim() : device.PlateNo;
                var ordSellerActor = effActor > 0 ? effActor : N(c, t, "SELECT COALESCE((SELECT id FROM app_users ORDER BY id LIMIT 1), 1)");
                GroupPriceResolver.EnsureRenewalSupplierSchema(c, t);
                var supQuote = GroupPriceResolver.ResolveRenewalSupplierAndCost(c, t, effCustomerId, device.ProductId, 12, old.Date > renDate ? old.Date : renDate, next, renDate, device.StockUnitId, supplierIdOverride);
                var estRenCost = customSupplierCostVnd is >= 0 ? customSupplierCostVnd.Value : supQuote.TotalCostVnd;

                Exec(c, t, @"INSERT INTO v7_orders(code,order_kind,customer_id,seller_id,seller_record_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,source,status,installer,installer_fee_vnd,no_install_fee,sale_source,duration_months,deduct_stock,collect_on_delivery,plate_no,imei,notes,activated_at,record_supplier_debt)
                    VALUES(lower(hex(randomblob(16))),'RENEWAL',$c,$actor,$sellerRec,$p,1,$price,$cost,'INTERNAL','PENDING','Gia hạn dịch vụ',0,1,$src,12,0,$cod,$plate,$imei,$notes,$act,$recSup)",
                    ("$c", effCustomerId), ("$actor", ordSellerActor), ("$sellerRec", resolvedSellerId), ("$p", device.ProductId),
                    ("$price", price), ("$cost", estRenCost), ("$src", resolvedSellerName),
                    ("$cod", paymentMethod == "CASH" ? 1 : 0), ("$plate", effPlate), ("$imei", device.Imei),
                    ("$notes", $"Đơn gia hạn ({source}): {device.Expires} → {nextStr}"), ("$act", renStr),
                    ("$recSup", recordSupplierDebt ? 1 : 0));
                var renOrderId = N(c, t, "SELECT last_insert_rowid()");
                var renOrderCode = $"GH7-{renOrderId:000000}";
                Exec(c, t, "UPDATE v7_orders SET code=$code WHERE id=$id", ("$code", renOrderCode), ("$id", renOrderId));

                Exec(c,t,@"INSERT INTO renewals(activation_id,v7_order_id,customer_id,seller_id,seller_name,source_type,duration_months,renewed_at,previous_expiry,new_expiry,amount_vnd,payment_method,renewal_supplier_id,renewal_cost_vnd,record_supplier_debt)
                   VALUES($a,$ord,$cust,$seller,$sellerName,$s,12,$renAt,$old,$next,$price,$pay,$supId,$renCost,$recSup)",
                   ("$a",activationId),("$ord",renOrderId),("$cust",effCustomerId),("$seller",resolvedSellerId),("$sellerName",resolvedSellerName),("$s",source),("$renAt",renStr),("$old",device.Expires),("$next",nextStr),("$price",price),("$pay",paymentMethod),
                   ("$supId", supQuote.SupplierId), ("$renCost", estRenCost), ("$recSup", recordSupplierDebt ? 1 : 0));
                var renewalId = N(c,t,"SELECT last_insert_rowid()");

                Exec(c, t, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,installer_fee_vnd,imei,plate_no,stock_unit_id,activation_id,renewal_id,prev_expiry,new_expiry,supplier_id)
                    VALUES($o,$p,1,$price,$cost,0,$imei,$plate,$sid,$aid,$rid,$prev,$next,$supId)",
                    ("$o", renOrderId), ("$p", device.ProductId), ("$price", price), ("$cost", estRenCost),
                    ("$imei", device.Imei), ("$plate", effPlate), ("$sid", device.StockUnitId), ("$aid", activationId), ("$rid", renewalId),
                    ("$prev", device.Expires), ("$next", nextStr), ("$supId", supQuote.SupplierId));
                Exec(c, t, "UPDATE v7_orders SET status='COMPLETED', completed_at=CURRENT_TIMESTAMP WHERE id=$id", ("$id", renOrderId));

                Exec(c,t,@"UPDATE activations
                   SET customer_id=$cust,
                       agency_name=CASE WHEN $tr=1 THEN $agency ELSE agency_name END,
                       seller_id=COALESCE($seller, seller_id),
                       plate_no=COALESCE($plate, plate_no),
                       owner_name=COALESCE($owner, owner_name),
                       owner_phone=COALESCE($phone, owner_phone),
                       expires_at=$new,
                       status='ACTIVE',
                       last_renewed_at=$renAt,
                       renewal_count=COALESCE(renewal_count,0)+1,
                       is_renewal_cancelled=0,
                       cancel_reason_id=NULL,
                       cancel_reason='',
                       cancelled_renewal_at='',
                       cancelled_renewal_by=NULL,
                       updated_at=datetime('now')
                   WHERE id=$id",
                   ("$cust",effCustomerId),
                   ("$tr",isTransferOnRenew ? 1 : 0),
                   ("$agency",effCustomerName),
                   ("$seller",resolvedSellerId),
                   ("$plate",newPlateNo is not null ? newPlateNo.Trim() : null),
                   ("$owner",newOwnerName is not null ? newOwnerName.Trim() : null),
                   ("$phone",newOwnerPhone is not null ? newOwnerPhone.Trim() : null),
                   ("$new",nextStr),
                   ("$renAt",renStr),
                   ("$id",activationId));

                if (isTransferOnRenew)
                {
                    Exec(c, t, "UPDATE stock_units SET customer_id=$cust WHERE id=$sid",
                        ("$cust", effCustomerId), ("$sid", device.StockUnitId));
                }

                var invoiceNo = "GH-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                var plateSegment = !string.IsNullOrWhiteSpace(effPlate) ? $" · Biển số: {effPlate}" : "";
                var sellerSegment = !string.IsNullOrWhiteSpace(resolvedSellerName) ? $" · NV bán hàng: {resolvedSellerName}" : "";
                var sellerNote = $"Đơn gia hạn {renOrderCode} · Thiết bị: {device.DeviceName} (IMEI: {device.Imei}{plateSegment}){sellerSegment}";
                Exec(c,t,@"INSERT INTO invoices(invoice_no,invoice_type,customer_id,v7_order_id,renewal_id,issued_at,due_at,amount_vnd,notes)
                   VALUES($no,'RENEWAL',$c,$ord,$r,$renIssued,date($renAt,'+30 days'),$price,$notes)",
                   ("$no",invoiceNo),("$c",effCustomerId),("$ord",renOrderId),("$r",renewalId),("$renIssued",renIssuedStr),("$renAt",renStr),("$price",price),("$notes",sellerNote));
                var invoiceId = N(c,t,"SELECT last_insert_rowid()");
                Exec(c,t,"INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$desc,$p,1,$price)",
                   ("$i",invoiceId),("$desc",sellerNote),("$p",device.ProductId),("$price",price));
                if (paymentMethod == "CASH" && price > 0)
                    InsertPayment(c,t,invoiceId,price,"CASH");
                GroupPriceResolver.SyncRenewalOrderSupplierInvoices(c, t, renOrderId, effActor, IsMainDeveloper(c, t, effActor));
                SyncUnlockedSellerCommissionInvoices(c,t);

                if (isTransferOnRenew)
                {
                    Log(c,t,"TRANSFER_AND_RENEW","ACTIVATION",activationId,
                        $"Chuyển đơn vị [{device.CustomerName}] -> [{effCustomerName}] & Gia hạn 12 tháng (Hạn mới: {nextStr} · Giá: {price:N0} VND · Nguồn: {source} · TB: {device.DeviceName} · Seller: {resolvedSellerName})");
                }
                else
                {
                    Log(c,t,"RENEW","ACTIVATION",activationId,$"Mới: {nextStr}; {price} VND; {source}; TB: {device.DeviceName}; Seller: {resolvedSellerName}");
                }
                return 0;
            });
            NotifyDevicesChanged();
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public void UpdateRenewal(long renewalId, long? sellerId, string? sellerName, string source, string renewedAt, string previousExpiry, string newExpiry, long amountVnd, string paymentMethod, long actorId = 0)
    {
        if (!(new[] { "TNM", "NCC", "HTX", "B2C" }).Contains(source) || !(new[] { "CASH", "DEBT" }).Contains(paymentMethod))
            throw new InvalidOperationException("Nguồn gia hạn / hình thức thanh toán không hợp lệ.");
        if (amountVnd < 0)
            throw new InvalidOperationException("Số tiền gia hạn không được âm.");
        string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"];
        if (!DateTime.TryParseExact((renewedAt ?? "").Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var renDate))
            throw new InvalidOperationException("Ngày gia hạn không hợp lệ.");
        if (!DateTime.TryParseExact((previousExpiry ?? "").Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var prevExpDate))
            throw new InvalidOperationException("Hạn cũ không hợp lệ.");
        if (!DateTime.TryParseExact((newExpiry ?? "").Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var newExpDate))
            throw new InvalidOperationException("Hạn mới không hợp lệ.");

        var renStr = renDate.ToString("yyyy-MM-dd");
        var prevExpStr = prevExpDate.ToString("yyyy-MM-dd");
        var newExpStr = newExpDate.ToString("yyyy-MM-dd");

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        if (effActor > 0) ActorId = effActor;
        using var scope = effActor > 0 ? AuditRuntime.As(effActor) : null;
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();
        try
        {
        Tx((c, t) =>
        {
            var isMainDev = IsMainDeveloper(c, t, effActor);
            if (effActor > 0 && !CanAdjustCompletedOrder(c, t, effActor))
                throw new UnauthorizedAccessException("Tài khoản không có quyền điều chỉnh đơn gia hạn đã hoàn thành (chỉ Kế toán, Chủ sở hữu hoặc Vai trò được chỉ định).");

            var cur = QueryTx(c, t, @"SELECT r.id, r.activation_id, r.is_locked, COALESCE(r.customer_id, a.customer_id), a.product_id,
                u.imei, COALESCE(a.plate_no,''),
                COALESCE(NULLIF(a.device_type_label,''), CASE WHEN p.sku='SP000001' THEN 'XANHGPS' WHEN p.sku='DX00002' THEN 'NASA-4G-21000' WHEN p.sku='DX00003' THEN 'TG2000' ELSE p.name END, p.sku),
                COALESCE(r.v7_order_id, 0),
                COALESCE(r.renewed_at,''), COALESCE(r.previous_expiry,''), COALESCE(r.new_expiry,''),
                COALESCE(r.amount_vnd,0), COALESCE(r.seller_name,''), COALESCE(r.payment_method,'DEBT')
                FROM renewals r
                JOIN activations a ON a.id=r.activation_id
                JOIN stock_units u ON u.id=a.stock_unit_id
                JOIN products p ON p.id=a.product_id
                WHERE r.id=$id AND r.deleted_at IS NULL",
                r => (Id: L(r, 0), ActId: L(r, 1), IsLocked: L(r, 2) == 1, CustId: L(r, 3), ProdId: L(r, 4), Imei: S(r, 5), PlateNo: S(r, 6), DeviceName: S(r, 7), RenOrdId: L(r, 8),
                      OldRenAt: S(r, 9), OldPrevExp: S(r, 10), OldNewExp: S(r, 11), OldAmt: L(r, 12), OldSeller: S(r, 13), OldPay: S(r, 14)),
                ("$id", renewalId)).SingleOrDefault();
            if (cur.Id == 0)
                throw new InvalidOperationException("Không tìm thấy lịch sử gia hạn hoặc bản ghi đã bị xóa.");

            var lockedInvCount = N(c, t, "SELECT COUNT(*) FROM invoices WHERE (renewal_id=$id OR ($ord>0 AND v7_order_id=$ord)) AND deleted_at IS NULL AND is_locked=1", ("$id", renewalId), ("$ord", cur.RenOrdId));
            if (!isMainDev && (cur.IsLocked || lockedInvCount > 0))
                throw new InvalidOperationException("Đợt gia hạn này đã được Kế toán chốt số / khóa số, không thể chỉnh sửa.");

            long? resolvedSellerId = sellerId is > 0 ? sellerId.Value : null;
            string resolvedSellerName = (sellerName ?? "").Trim();
            if (resolvedSellerId.HasValue)
            {
                var foundLabel = QueryTx(c, t, "SELECT code||' — '||full_name FROM v7_sellers WHERE id=$id AND deleted_at IS NULL", r => S(r, 0), ("$id", resolvedSellerId.Value)).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(foundLabel)) resolvedSellerName = foundLabel;
            }
            else if (!string.IsNullOrWhiteSpace(resolvedSellerName))
            {
                var matchedId = N(c, t, "SELECT COALESCE((SELECT id FROM v7_sellers WHERE deleted_at IS NULL AND (code=$s OR full_name=$s OR (code||' — '||full_name)=$s OR $s LIKE '%'||code||'%' OR $s LIKE '%'||full_name||'%') LIMIT 1), 0)", ("$s", resolvedSellerName));
                if (matchedId > 0)
                {
                    resolvedSellerId = matchedId;
                    var foundLabel = QueryTx(c, t, "SELECT code||' — '||full_name FROM v7_sellers WHERE id=$id", r => S(r, 0), ("$id", matchedId)).FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(foundLabel)) resolvedSellerName = foundLabel;
                }
            }

            Exec(c, t, @"UPDATE renewals
                SET seller_id=$seller, seller_name=$sellerName, source_type=$src,
                    renewed_at=$renAt, previous_expiry=$prevExp, new_expiry=$newExp,
                    amount_vnd=$amt, payment_method=$pay
                WHERE id=$id",
                ("$seller", resolvedSellerId), ("$sellerName", resolvedSellerName), ("$src", source),
                ("$renAt", renStr), ("$prevExp", prevExpStr), ("$newExp", newExpStr),
                ("$amt", amountVnd), ("$pay", paymentMethod), ("$id", renewalId));

            // Đồng bộ ngược về Đơn gia hạn GH7 (v7_orders & v7_order_lines) để Đơn hàng - Thiết bị - Kế toán luôn khớp 100%
            if (cur.RenOrdId > 0)
            {
                GroupPriceResolver.EnsureRenewalSupplierSchema(c, t);
                var calcMonths = newExpDate > prevExpDate ? Math.Max(1, (int)Math.Round((newExpDate - prevExpDate).TotalDays / 30.4375)) : 12;
                var datesChanged = !string.Equals(cur.OldPrevExp, prevExpStr, StringComparison.OrdinalIgnoreCase) || !string.Equals(cur.OldNewExp, newExpStr, StringComparison.OrdinalIgnoreCase);
                var existingSupAndCost = QueryTx(c, t, "SELECT COALESCE(supplier_id,0), COALESCE(unit_cost_snapshot_vnd,0), COALESCE(stock_unit_id,0), COALESCE(is_custom_cost,0) FROM v7_order_lines WHERE order_id=$ord AND (renewal_id=$r OR activation_id=$act) AND deleted_at IS NULL LIMIT 1",
                    r => (SupId: L(r, 0), Cost: L(r, 1), StockUnitId: L(r, 2), IsCustomCost: L(r, 3) == 1),
                    ("$ord", cur.RenOrdId), ("$r", renewalId), ("$act", cur.ActId)).FirstOrDefault();
                var supQuote = GroupPriceResolver.ResolveRenewalSupplierAndCost(
                    c, t, cur.CustId, cur.ProdId, calcMonths, prevExpDate > renDate ? prevExpDate : renDate, newExpDate, renDate,
                    existingSupAndCost.StockUnitId > 0 ? existingSupAndCost.StockUnitId : null,
                    existingSupAndCost.SupId > 0 ? existingSupAndCost.SupId : null);
                var nextCost = existingSupAndCost.IsCustomCost && existingSupAndCost.Cost >= 0
                    ? existingSupAndCost.Cost
                    : (datesChanged || existingSupAndCost.Cost <= 0 ? supQuote.TotalCostVnd : existingSupAndCost.Cost);

                Exec(c, t, @"UPDATE v7_order_lines
                    SET prev_expiry=$prevExp, new_expiry=$newExp, unit_price_vnd=$amt, unit_cost_snapshot_vnd=$cost, supplier_id=$sup
                    WHERE order_id=$ord AND (renewal_id=$r OR activation_id=$act) AND deleted_at IS NULL",
                    ("$prevExp", prevExpStr), ("$newExp", newExpStr), ("$amt", amountVnd), ("$cost", nextCost), ("$sup", supQuote.SupplierId),
                    ("$ord", cur.RenOrdId), ("$r", renewalId), ("$act", cur.ActId));
                Exec(c, t, "UPDATE renewals SET renewal_supplier_id=$sup, renewal_cost_vnd=$cost, duration_months=$dur WHERE id=$id",
                    ("$sup", supQuote.SupplierId), ("$cost", nextCost), ("$dur", calcMonths), ("$id", renewalId));
                RecalculateV7OrderHeaderFromLines(c, t, cur.RenOrdId);
                var totalOrdCost = N(c, t, "SELECT COALESCE(SUM(quantity * unit_cost_snapshot_vnd), 0) FROM v7_order_lines WHERE order_id=$ord AND deleted_at IS NULL", ("$ord", cur.RenOrdId));
                Exec(c, t, @"UPDATE v7_orders
                    SET seller_record_id=COALESCE($seller, seller_record_id),
                        sale_source=CASE WHEN $sellerName<>'' THEN $sellerName ELSE sale_source END,
                        activated_at=$renAt,
                        unit_cost_snapshot_vnd=$cost
                    WHERE id=$ord AND deleted_at IS NULL",
                    ("$seller", resolvedSellerId), ("$sellerName", resolvedSellerName), ("$renAt", renStr), ("$cost", totalOrdCost), ("$ord", cur.RenOrdId));
            }

            // Cập nhật lại thời gian gia hạn (expires_at) & ngày gia hạn gần nhất của thiết bị theo đợt gia hạn mới nhất còn hiệu lực
            var latestExp = QueryTx(c, t, @"SELECT new_expiry FROM renewals
                WHERE activation_id=$act AND deleted_at IS NULL
                ORDER BY renewed_at DESC, id DESC LIMIT 1",
                r => S(r, 0), ("$act", cur.ActId)).FirstOrDefault();
            var latestRenAt = QueryTx(c, t, @"SELECT COALESCE(MAX(renewed_at),'') FROM renewals
                WHERE activation_id=$act AND deleted_at IS NULL",
                r => S(r, 0), ("$act", cur.ActId)).FirstOrDefault() ?? "";
            if (!string.IsNullOrWhiteSpace(latestExp))
            {
                Exec(c, t, "UPDATE activations SET expires_at=$exp, last_renewed_at=$lat, updated_at=datetime('now'), updated_by=$actor WHERE id=$act",
                    ("$exp", latestExp), ("$lat", latestRenAt), ("$actor", effActor > 0 ? effActor : null), ("$act", cur.ActId));
            }

            // Đồng bộ Chứng từ Kế toán (invoices, invoice_lines, payments, payment_allocations)
            var plateSeg = !string.IsNullOrWhiteSpace(cur.PlateNo) ? $" · Biển số: {cur.PlateNo}" : "";
            var sellerSeg = !string.IsNullOrWhiteSpace(resolvedSellerName) ? $" · NV bán hàng: {resolvedSellerName}" : "";
            var sellerNote = $"Gia hạn 12 tháng · Thiết bị: {cur.DeviceName} (IMEI: {cur.Imei}{plateSeg}){sellerSeg}";
            var invId = N(c, t, "SELECT COALESCE((SELECT id FROM invoices WHERE renewal_id=$r AND invoice_type='RENEWAL' AND deleted_at IS NULL ORDER BY id DESC LIMIT 1), 0)", ("$r", renewalId));
            var grpOrdInvId = invId == 0 && cur.RenOrdId > 0
                ? N(c, t, "SELECT COALESCE((SELECT id FROM invoices WHERE v7_order_id=$ord AND invoice_type='RENEWAL' AND deleted_at IS NULL ORDER BY id DESC LIMIT 1), 0)", ("$ord", cur.RenOrdId))
                : 0;

            if (invId > 0)
            {
                Exec(c, t, @"UPDATE invoices SET customer_id=$c, issued_at=$renAt, due_at=date($renAt,'+30 days'), amount_vnd=$amt, notes=$notes
                    WHERE id=$inv",
                    ("$c", cur.CustId), ("$renAt", renStr), ("$amt", amountVnd), ("$notes", sellerNote), ("$inv", invId));
                Exec(c, t, @"UPDATE invoice_lines SET description=$desc, product_id=$p, unit_price_vnd=$amt
                    WHERE invoice_id=$inv AND deleted_at IS NULL",
                    ("$desc", sellerNote), ("$p", cur.ProdId), ("$amt", amountVnd), ("$inv", invId));

                var allocs = QueryTx(c, t, "SELECT id, payment_id, allocated_vnd FROM payment_allocations WHERE invoice_id=$inv AND deleted_at IS NULL",
                    r => (AllocId: L(r, 0), PayId: L(r, 1), Amt: L(r, 2)), ("$inv", invId));

                if (paymentMethod == "DEBT" || amountVnd == 0)
                {
                    foreach (var al in allocs)
                    {
                        Exec(c, t, "UPDATE payment_allocations SET deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=$id", ("$id", al.AllocId));
                        if (N(c, t, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p AND deleted_at IS NULL", ("$p", al.PayId)) == 0)
                            Exec(c, t, "UPDATE payments SET deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=$p AND deleted_at IS NULL", ("$p", al.PayId));
                    }
                    Exec(c, t, "UPDATE invoices SET status=$st WHERE id=$inv", ("$st", amountVnd == 0 ? "PAID" : "OPEN"), ("$inv", invId));
                }
                else // CASH && amountVnd > 0
                {
                    if (allocs.Count == 1)
                    {
                        Exec(c, t, "UPDATE payment_allocations SET allocated_vnd=$amt WHERE id=$id", ("$amt", amountVnd), ("$id", allocs[0].AllocId));
                        Exec(c, t, "UPDATE payments SET amount_vnd=$amt, paid_at=$renAt WHERE id=$p", ("$amt", amountVnd), ("$renAt", renStr), ("$p", allocs[0].PayId));
                        Exec(c, t, "UPDATE invoices SET status='PAID' WHERE id=$inv", ("$inv", invId));
                    }
                    else
                    {
                        foreach (var al in allocs)
                        {
                            Exec(c, t, "UPDATE payment_allocations SET deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=$id", ("$id", al.AllocId));
                            if (N(c, t, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p AND deleted_at IS NULL", ("$p", al.PayId)) == 0)
                                Exec(c, t, "UPDATE payments SET deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=$p AND deleted_at IS NULL", ("$p", al.PayId));
                        }
                        InsertPayment(c, t, invId, amountVnd, "CASH");
                    }
                }
            }
            else if (grpOrdInvId > 0 && cur.RenOrdId > 0)
            {
                // Đơn gia hạn gộp nhiều xe (GH7): tính lại tổng hóa đơn từ toàn bộ các dòng đơn gia hạn đang hiệu lực
                var newOrdTotal = N(c, t, "SELECT COALESCE(SUM(quantity * unit_price_vnd), 0) FROM v7_order_lines WHERE order_id=$ord AND deleted_at IS NULL", ("$ord", cur.RenOrdId));
                Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$inv", ("$amt", newOrdTotal), ("$inv", grpOrdInvId));
                Exec(c, t, "UPDATE invoice_lines SET deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE invoice_id=$inv AND deleted_at IS NULL", ("$inv", grpOrdInvId));
                var ordCode = QueryTx(c, t, "SELECT code FROM v7_orders WHERE id=$ord", r => S(r, 0), ("$ord", cur.RenOrdId)).FirstOrDefault() ?? $"GH7-{cur.RenOrdId:000000}";
                var grpLines = QueryTx(c, t, @"SELECT l.product_id, p.name, SUM(l.quantity), l.unit_price_vnd
                    FROM v7_order_lines l JOIN products p ON p.id=l.product_id
                    WHERE l.order_id=$ord AND l.deleted_at IS NULL
                    GROUP BY l.product_id, p.name, l.unit_price_vnd",
                    r => (ProdId: L(r, 0), Name: S(r, 1), Qty: L(r, 2), Price: L(r, 3)), ("$ord", cur.RenOrdId));
                foreach (var gl in grpLines)
                {
                    Exec(c, t, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,$q,$u)",
                        ("$i", grpOrdInvId), ("$d", $"Đơn gia hạn {ordCode} · {gl.Name}"), ("$p", gl.ProdId), ("$q", gl.Qty), ("$u", gl.Price));
                }
                RecalculateInvoiceSettlementStatus(c, t, grpOrdInvId);
            }
            else if (amountVnd > 0)
            {
                var invoiceNo = "GH-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                Exec(c, t, @"INSERT INTO invoices(invoice_no,invoice_type,customer_id,v7_order_id,renewal_id,issued_at,due_at,amount_vnd,notes)
                   VALUES($no,'RENEWAL',$c,$ord,$r,$renAt,date($renAt,'+30 days'),$price,$notes)",
                   ("$no", invoiceNo), ("$c", cur.CustId), ("$ord", cur.RenOrdId > 0 ? cur.RenOrdId : null), ("$r", renewalId), ("$renAt", renStr), ("$price", amountVnd), ("$notes", sellerNote));
                var newInvId = N(c, t, "SELECT last_insert_rowid()");
                Exec(c, t, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$desc,$p,1,$price)",
                   ("$i", newInvId), ("$desc", sellerNote), ("$p", cur.ProdId), ("$price", amountVnd));
                if (paymentMethod == "CASH")
                    InsertPayment(c, t, newInvId, amountVnd, "CASH");
            }

            if (cur.RenOrdId > 0)
                GroupPriceResolver.SyncRenewalOrderSupplierInvoices(c, t, cur.RenOrdId, effActor, IsMainDeveloper(c, t, effActor));
            SyncUnlockedSellerCommissionInvoices(c, t);
            var actorLabel = effActor > 0
                ? QueryTx(c, t, "SELECT CASE WHEN COALESCE(TRIM(display_name),'')<>'' THEN TRIM(display_name) || ' (' || username || ')' ELSE username END FROM app_users WHERE id=$u", r => S(r, 0), ("$u", effActor)).FirstOrDefault() ?? $"User#{effActor}"
                : "Hệ thống";
            var ordCodeForLog = cur.RenOrdId > 0
                ? (QueryTx(c, t, "SELECT code FROM v7_orders WHERE id=$ord", r => S(r, 0), ("$ord", cur.RenOrdId)).FirstOrDefault() ?? $"GH7-{cur.RenOrdId:000000}")
                : $"GH#{renewalId}";
            var renDiffs = new List<string>();
            if (!string.Equals(cur.OldNewExp, newExpStr, StringComparison.OrdinalIgnoreCase))
                renDiffs.Add($"Ngày hết hạn (Hạn mới): {cur.OldNewExp} → {newExpStr}");
            if (!string.Equals(cur.OldPrevExp, prevExpStr, StringComparison.OrdinalIgnoreCase))
                renDiffs.Add($"Hạn cũ: {cur.OldPrevExp} → {prevExpStr}");
            if (!string.Equals(cur.OldRenAt, renStr, StringComparison.OrdinalIgnoreCase))
                renDiffs.Add($"Ngày GH: {cur.OldRenAt} → {renStr}");
            if (cur.OldAmt != amountVnd)
                renDiffs.Add($"Số tiền: {cur.OldAmt:N0} ₫ → {amountVnd:N0} ₫");
            if (!string.Equals(cur.OldPay, paymentMethod, StringComparison.OrdinalIgnoreCase))
                renDiffs.Add($"TT: {cur.OldPay} → {paymentMethod}");
            if (!string.Equals(cur.OldSeller, resolvedSellerName, StringComparison.Ordinal))
                renDiffs.Add($"NV bán hàng: {(string.IsNullOrWhiteSpace(cur.OldSeller) ? "—" : cur.OldSeller)} → {(string.IsNullOrWhiteSpace(resolvedSellerName) ? "—" : resolvedSellerName)}");
            var renDiffSummary = renDiffs.Count > 0 ? string.Join(" · ", renDiffs) : $"Xác nhận giữ nguyên hạn {prevExpStr} → {newExpStr} ({amountVnd:N0} ₫)";
            var fullLogMsg = $"[{actorLabel}] Cập nhật gia hạn {ordCodeForLog} · IMEI {StripDelSuffix(cur.Imei)}{(string.IsNullOrWhiteSpace(cur.PlateNo) ? "" : $" ({cur.PlateNo})")}: {renDiffSummary}";
            Log(c, t, "UPDATE_RENEWAL", "RENEWAL", renewalId, fullLogMsg);
            Log(c, t, "UPDATE_RENEWAL", "ACTIVATION", cur.ActId, fullLogMsg);
            return 0;
        });
        NotifyDevicesChanged();
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public void DeleteRenewal(long renewalId, long actorId = 0)
    {
        var effActor = actorId > 0 ? actorId : ActorId;
        if (effActor > 0) ActorId = effActor;
        using var scope = effActor > 0 ? AuditRuntime.As(effActor) : null;
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();
        Tx((c, t) =>
        {
            var isMainDev = IsMainDeveloper(c, t, effActor);
            var cur = QueryTx(c, t, @"SELECT r.id, r.activation_id, r.previous_expiry, r.new_expiry, r.amount_vnd, r.seller_name, r.is_locked, COALESCE(r.v7_order_id,0)
                FROM renewals r WHERE r.id=$id AND r.deleted_at IS NULL",
                r => (Id: L(r, 0), ActId: L(r, 1), PrevExp: S(r, 2), NewExp: S(r, 3), Amt: L(r, 4), Seller: S(r, 5), IsLocked: L(r, 6) == 1, RenOrdId: L(r, 7)),
                ("$id", renewalId)).SingleOrDefault();
            if (cur.Id == 0)
                throw new InvalidOperationException("Không tìm thấy lịch sử gia hạn hoặc bản ghi đã bị xóa.");

            var lockedInvCount = N(c, t, "SELECT COUNT(*) FROM invoices WHERE (renewal_id=$id OR ($ord>0 AND v7_order_id=$ord)) AND deleted_at IS NULL AND is_locked=1", ("$id", renewalId), ("$ord", cur.RenOrdId));
            if (!isMainDev && (cur.IsLocked || lockedInvCount > 0))
                throw new InvalidOperationException("Đợt gia hạn này đã được Kế toán chốt số / khóa số, không thể xóa.");

            if (isMainDev)
            {
                // Xóa cứng (Hard Delete) cho Role Main (ẩn): xóa toàn bộ chứng từ kế toán gắn với đợt gia hạn và bản ghi gia hạn
                var invIds = QueryTx(c, t, "SELECT id FROM invoices WHERE renewal_id=$r OR ($ord>0 AND v7_order_id=$ord AND (SELECT COUNT(*) FROM renewals r2 WHERE r2.v7_order_id=$ord)=1)", r => L(r, 0), ("$r", renewalId), ("$ord", cur.RenOrdId));
                foreach (var invId in invIds)
                {
                    var payIds = QueryTx(c, t, "SELECT payment_id FROM payment_allocations WHERE invoice_id=$i", r => L(r, 0), ("$i", invId));
                    Exec(c, t, "DELETE FROM payment_allocations WHERE invoice_id=$i", ("$i", invId));
                    foreach (var pid in payIds)
                    {
                        if (N(c, t, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p", ("$p", pid)) == 0)
                            Exec(c, t, "DELETE FROM payments WHERE id=$p", ("$p", pid));
                    }
                    Exec(c, t, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", invId));
                    Exec(c, t, "DELETE FROM invoices WHERE id=$i", ("$i", invId));
                }
                if (cur.RenOrdId > 0)
                {
                    Exec(c, t, "DELETE FROM v7_order_lines WHERE order_id=$ord AND (renewal_id=$id OR activation_id=$act)", ("$ord", cur.RenOrdId), ("$id", renewalId), ("$act", cur.ActId));
                }
                Exec(c, t, "DELETE FROM renewals WHERE id=$id", ("$id", renewalId));
                if (cur.RenOrdId > 0)
                {
                    var remCnt = N(c, t, "SELECT COUNT(*) FROM renewals WHERE v7_order_id=$ord", ("$ord", cur.RenOrdId));
                    if (remCnt == 0)
                    {
                        Exec(c, t, "UPDATE v7_orders SET status='CANCELLED' WHERE id=$ord AND status='COMPLETED'", ("$ord", cur.RenOrdId));
                        Exec(c, t, "DELETE FROM v7_order_events WHERE order_id=$ord", ("$ord", cur.RenOrdId));
                        Exec(c, t, "DELETE FROM v7_order_lines WHERE order_id=$ord", ("$ord", cur.RenOrdId));
                        Exec(c, t, "DELETE FROM v7_orders WHERE id=$ord", ("$ord", cur.RenOrdId));
                    }
                    else
                    {
                        RecalculateV7OrderHeaderFromLines(c, t, cur.RenOrdId);
                        var grpInvId = N(c, t, "SELECT COALESCE((SELECT id FROM invoices WHERE v7_order_id=$ord AND invoice_type='RENEWAL' ORDER BY id DESC LIMIT 1), 0)", ("$ord", cur.RenOrdId));
                        if (grpInvId > 0)
                        {
                            var newOrdTot = N(c, t, "SELECT COALESCE(SUM(quantity * unit_price_vnd), 0) FROM v7_order_lines WHERE order_id=$ord AND deleted_at IS NULL", ("$ord", cur.RenOrdId));
                            Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", newOrdTot), ("$i", grpInvId));
                            Exec(c, t, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", grpInvId));
                            var ordCode = QueryTx(c, t, "SELECT code FROM v7_orders WHERE id=$ord", r => S(r, 0), ("$ord", cur.RenOrdId)).FirstOrDefault() ?? $"GH7-{cur.RenOrdId:000000}";
                            var grpLines = QueryTx(c, t, @"SELECT l.product_id, p.name, SUM(l.quantity), l.unit_price_vnd
                                FROM v7_order_lines l JOIN products p ON p.id=l.product_id
                                WHERE l.order_id=$ord AND l.deleted_at IS NULL
                                GROUP BY l.product_id, p.name, l.unit_price_vnd",
                                r => (ProdId: L(r, 0), Name: S(r, 1), Qty: L(r, 2), Price: L(r, 3)), ("$ord", cur.RenOrdId));
                            foreach (var gl in grpLines)
                            {
                                Exec(c, t, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,$q,$u)",
                                    ("$i", grpInvId), ("$d", $"Đơn gia hạn {ordCode} · {gl.Name}"), ("$p", gl.ProdId), ("$q", gl.Qty), ("$u", gl.Price));
                            }
                            RecalculateInvoiceSettlementStatus(c, t, grpInvId);
                        }
                        GroupPriceResolver.SyncRenewalOrderSupplierInvoices(c, t, cur.RenOrdId, effActor, isMainDev: true);
                    }
                }
            }
            else
            {
                var nowDelIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                // 1. Xóa mềm đợt gia hạn cho các Role khác
                Exec(c, t, "UPDATE renewals SET deleted_at=$now WHERE id=$id", ("$now", nowDelIso), ("$id", renewalId));

                // 2. Xóa mềm chứng từ kế toán & đơn gia hạn nếu đơn chỉ có 1 xe này, hoặc giảm trừ nếu đơn gộp nhiều xe
                var invIds = QueryTx(c, t, "SELECT id FROM invoices WHERE (renewal_id=$r OR ($ord>0 AND v7_order_id=$ord AND (SELECT COUNT(*) FROM renewals r2 WHERE r2.v7_order_id=$ord AND r2.deleted_at IS NULL)=0)) AND deleted_at IS NULL", r => L(r, 0), ("$r", renewalId), ("$ord", cur.RenOrdId));
                foreach (var invId in invIds)
                {
                    var payIds = QueryTx(c, t, "SELECT payment_id FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", r => L(r, 0), ("$i", invId));
                    Exec(c, t, "UPDATE payment_allocations SET deleted_at=$now WHERE invoice_id=$i AND deleted_at IS NULL", ("$now", nowDelIso), ("$i", invId));
                    foreach (var pid in payIds)
                    {
                        if (N(c, t, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p AND deleted_at IS NULL", ("$p", pid)) == 0)
                            Exec(c, t, "UPDATE payments SET deleted_at=$now WHERE id=$p AND deleted_at IS NULL", ("$now", nowDelIso), ("$p", pid));
                    }
                    Exec(c, t, "UPDATE invoice_lines SET deleted_at=$now WHERE invoice_id=$i AND deleted_at IS NULL", ("$now", nowDelIso), ("$i", invId));
                    Exec(c, t, "UPDATE invoices SET status='VOID', deleted_at=$now WHERE id=$i", ("$now", nowDelIso), ("$i", invId));
                }
                if (cur.RenOrdId > 0)
                {
                    var remActiveRens = N(c, t, "SELECT COUNT(*) FROM renewals WHERE v7_order_id=$ord AND deleted_at IS NULL", ("$ord", cur.RenOrdId));
                    if (remActiveRens == 0)
                    {
                        Exec(c, t, "UPDATE v7_order_lines SET renewal_id=NULL, activation_id=NULL, stock_unit_id=NULL, deleted_at=$now WHERE order_id=$ord AND deleted_at IS NULL", ("$now", nowDelIso), ("$ord", cur.RenOrdId));
                        Exec(c, t, "UPDATE v7_orders SET status='CANCELLED', deleted_at=$now WHERE id=$ord", ("$now", nowDelIso), ("$ord", cur.RenOrdId));
                    }
                    else
                    {
                        Exec(c, t, "UPDATE v7_order_lines SET renewal_id=NULL, activation_id=NULL, stock_unit_id=NULL, deleted_at=$now WHERE order_id=$ord AND (renewal_id=$id OR activation_id=$act) AND deleted_at IS NULL",
                            ("$now", nowDelIso), ("$ord", cur.RenOrdId), ("$id", renewalId), ("$act", cur.ActId));
                        RecalculateV7OrderHeaderFromLines(c, t, cur.RenOrdId);
                        var grpInvId = N(c, t, "SELECT COALESCE((SELECT id FROM invoices WHERE v7_order_id=$ord AND invoice_type='RENEWAL' AND deleted_at IS NULL ORDER BY id DESC LIMIT 1), 0)", ("$ord", cur.RenOrdId));
                        if (grpInvId > 0)
                        {
                            var newOrdTot = N(c, t, "SELECT COALESCE(SUM(quantity * unit_price_vnd), 0) FROM v7_order_lines WHERE order_id=$ord AND deleted_at IS NULL", ("$ord", cur.RenOrdId));
                            Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", newOrdTot), ("$i", grpInvId));
                            Exec(c, t, "UPDATE invoice_lines SET deleted_at=$now WHERE invoice_id=$i AND deleted_at IS NULL", ("$now", nowDelIso), ("$i", grpInvId));
                            var ordCode = QueryTx(c, t, "SELECT code FROM v7_orders WHERE id=$ord", r => S(r, 0), ("$ord", cur.RenOrdId)).FirstOrDefault() ?? $"GH7-{cur.RenOrdId:000000}";
                            var grpLines = QueryTx(c, t, @"SELECT l.product_id, p.name, SUM(l.quantity), l.unit_price_vnd
                                FROM v7_order_lines l JOIN products p ON p.id=l.product_id
                                WHERE l.order_id=$ord AND l.deleted_at IS NULL
                                GROUP BY l.product_id, p.name, l.unit_price_vnd",
                                r => (ProdId: L(r, 0), Name: S(r, 1), Qty: L(r, 2), Price: L(r, 3)), ("$ord", cur.RenOrdId));
                            foreach (var gl in grpLines)
                            {
                                Exec(c, t, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,$q,$u)",
                                    ("$i", grpInvId), ("$d", $"Đơn gia hạn {ordCode} · {gl.Name}"), ("$p", gl.ProdId), ("$q", gl.Qty), ("$u", gl.Price));
                            }
                            RecalculateInvoiceSettlementStatus(c, t, grpInvId);
                        }
                        GroupPriceResolver.SyncRenewalOrderSupplierInvoices(c, t, cur.RenOrdId, effActor, isMainDev: false);
                    }
                }
            }

            // 3. Khôi phục / tính lại thời gian hết hạn (expires_at) & bộ đếm gia hạn của thiết bị
            var remainingLatestExp = QueryTx(c, t, @"SELECT new_expiry FROM renewals
                WHERE activation_id=$act AND deleted_at IS NULL
                ORDER BY renewed_at DESC, id DESC LIMIT 1",
                r => S(r, 0), ("$act", cur.ActId)).FirstOrDefault();
            var revertedExp = !string.IsNullOrWhiteSpace(remainingLatestExp) ? remainingLatestExp : cur.PrevExp;
            var remRenCnt = N(c, t, "SELECT COUNT(*) FROM renewals WHERE activation_id=$act AND deleted_at IS NULL", ("$act", cur.ActId));
            var remLastAt = QueryTx(c, t, "SELECT COALESCE(MAX(renewed_at),'') FROM renewals WHERE activation_id=$act AND deleted_at IS NULL", r => S(r, 0), ("$act", cur.ActId)).FirstOrDefault() ?? "";
            if (!string.IsNullOrWhiteSpace(revertedExp))
            {
                Exec(c, t, "UPDATE activations SET expires_at=$exp, renewal_count=$cnt, last_renewed_at=$lat WHERE id=$act",
                    ("$exp", revertedExp), ("$cnt", remRenCnt), ("$lat", remLastAt), ("$act", cur.ActId));
            }

            // 4. Đồng bộ lại các chứng từ Hoa hồng Seller chưa chốt số
            SyncUnlockedSellerCommissionInvoices(c, t);

            Log(c, t, "DELETE_RENEWAL", "RENEWAL", renewalId, $"Xóa lịch sử gia hạn #{renewalId} ({cur.Amt:N0} VND, Seller: {cur.Seller}) · Hạn TB khôi phục về {revertedExp}");
            return 0;
        });
        NotifyDevicesChanged();
    }

    public void SetRenewalLock(long renewalId, bool locked)
    {
        Tx((c, t) =>
        {
            if (N(c, t, "SELECT COUNT(*) FROM renewals WHERE id=$id AND deleted_at IS NULL", ("$id", renewalId)) == 0)
                throw new InvalidOperationException("Không tìm thấy đợt gia hạn.");
            var lockVal = locked ? 1 : 0;
            Exec(c, t, @"UPDATE renewals SET is_locked=$l,
                locked_at=CASE WHEN $l=1 THEN datetime('now','localtime') ELSE NULL END,
                locked_by=CASE WHEN $l=1 THEN $actor ELSE NULL END
                WHERE id=$id",
                ("$l", lockVal), ("$actor", ActorId > 0 ? ActorId : null), ("$id", renewalId));
            Exec(c, t, @"UPDATE invoices SET is_locked=$l,
                locked_at=CASE WHEN $l=1 THEN datetime('now','localtime') ELSE NULL END,
                locked_by=CASE WHEN $l=1 THEN $actor ELSE NULL END
                WHERE renewal_id=$id AND deleted_at IS NULL",
                ("$l", lockVal), ("$actor", ActorId > 0 ? ActorId : null), ("$id", renewalId));
            Log(c, t, locked ? "LOCK_RENEWAL" : "UNLOCK_RENEWAL", "RENEWAL", renewalId, locked ? "Kế toán chốt số / khóa số đợt gia hạn" : "Mở khóa đợt gia hạn");
            return 0;
        });
    }

    public void SetInvoiceLock(long invoiceId, bool locked)
    {
        Tx((c, t) =>
        {
            var inv = QueryTx(c, t, "SELECT id, invoice_no, renewal_id FROM invoices WHERE id=$id AND deleted_at IS NULL",
                r => (Id: L(r, 0), No: S(r, 1), RenId: r.IsDBNull(2) ? (long?)null : L(r, 2)), ("$id", invoiceId)).SingleOrDefault();
            if (inv.Id == 0)
                throw new InvalidOperationException("Không tìm thấy chứng từ kế toán.");
            var lockVal = locked ? 1 : 0;
            Exec(c, t, @"UPDATE invoices SET is_locked=$l,
                locked_at=CASE WHEN $l=1 THEN datetime('now','localtime') ELSE NULL END,
                locked_by=CASE WHEN $l=1 THEN $actor ELSE NULL END
                WHERE id=$id",
                ("$l", lockVal), ("$actor", ActorId > 0 ? ActorId : null), ("$id", invoiceId));
            if (inv.RenId is > 0)
            {
                Exec(c, t, @"UPDATE renewals SET is_locked=$l,
                    locked_at=CASE WHEN $l=1 THEN datetime('now','localtime') ELSE NULL END,
                    locked_by=CASE WHEN $l=1 THEN $actor ELSE NULL END
                    WHERE id=$rid AND deleted_at IS NULL",
                    ("$l", lockVal), ("$actor", ActorId > 0 ? ActorId : null), ("$rid", inv.RenId.Value));
            }
            Log(c, t, locked ? "LOCK_INVOICE" : "UNLOCK_INVOICE", "INVOICE", invoiceId, $"{(locked ? "Kế toán chốt số" : "Mở khóa")} chứng từ {inv.No}");
            return 0;
        });
    }

    public int LockInvoicesBatch(IEnumerable<long> invoiceIds, bool locked)
    {
        var ids = invoiceIds.Distinct().ToList();
        if (ids.Count == 0) return 0;
        return Tx((c, t) =>
        {
            var lockVal = locked ? 1 : 0;
            var count = 0;
            foreach (var invId in ids)
            {
                var renId = N(c, t, "SELECT COALESCE(renewal_id, 0) FROM invoices WHERE id=$id AND deleted_at IS NULL", ("$id", invId));
                Exec(c, t, @"UPDATE invoices SET is_locked=$l,
                    locked_at=CASE WHEN $l=1 THEN datetime('now','localtime') ELSE NULL END,
                    locked_by=CASE WHEN $l=1 THEN $actor ELSE NULL END
                    WHERE id=$id AND deleted_at IS NULL",
                    ("$l", lockVal), ("$actor", ActorId > 0 ? ActorId : null), ("$id", invId));
                if (renId > 0)
                {
                    Exec(c, t, @"UPDATE renewals SET is_locked=$l,
                        locked_at=CASE WHEN $l=1 THEN datetime('now','localtime') ELSE NULL END,
                        locked_by=CASE WHEN $l=1 THEN $actor ELSE NULL END
                        WHERE id=$rid AND deleted_at IS NULL",
                        ("$l", lockVal), ("$actor", ActorId > 0 ? ActorId : null), ("$rid", renId));
                }
                count++;
            }
            Log(c, t, locked ? "LOCK_BATCH" : "UNLOCK_BATCH", "FINANCE", 0, $"{(locked ? "Chốt số hàng loạt" : "Mở khóa hàng loạt")} {count} chứng từ kế toán");
            return count;
        });
    }

    public int SettleAndLockInvoicesBatch(IEnumerable<long> invoiceIds)
    {
        var ids = invoiceIds.Distinct().ToList();
        if (ids.Count == 0) return 0;
        return Tx((c, t) =>
        {
            var count = 0;
            foreach (var invId in ids)
            {
                var renId = N(c, t, "SELECT COALESCE(renewal_id, 0) FROM invoices WHERE id=$id AND deleted_at IS NULL", ("$id", invId));
                Exec(c, t, @"UPDATE invoices
                    SET status='PAID',
                        is_locked=1,
                        locked_at=COALESCE(NULLIF(locked_at,''), datetime('now','+7 hours')),
                        locked_by=COALESCE(locked_by, $actor)
                    WHERE id=$id AND deleted_at IS NULL AND status<>'VOID'",
                    ("$actor", ActorId > 0 ? ActorId : null), ("$id", invId));
                if (renId > 0)
                {
                    Exec(c, t, @"UPDATE renewals
                        SET is_locked=1,
                            locked_at=COALESCE(NULLIF(locked_at,''), datetime('now','+7 hours')),
                            locked_by=COALESCE(locked_by, $actor)
                        WHERE id=$rid AND deleted_at IS NULL",
                        ("$actor", ActorId > 0 ? ActorId : null), ("$rid", renId));
                }
                count++;
            }
            Log(c, t, "SETTLE_LOCK_BATCH", "FINANCE", 0, $"Tất toán & chốt số đưa công nợ về 0 cho {count} chứng từ");
            return count;
        });
    }

    private static void SyncUnlockedSellerCommissionInvoices(SqliteConnection c, SqliteTransaction t)
    {
        var sellers = QueryTx(c, t, @"
            SELECT s.id, s.code, s.full_name, COALESCE(s.order_commission_vnd,0), COALESCE(s.renewal_commission_vnd,0),
                   (SELECT COALESCE(SUM(o.quantity),0) FROM v7_orders o LEFT JOIN customers cu ON cu.id=o.customer_id
                    WHERE o.deleted_at IS NULL AND o.status='COMPLETED' AND COALESCE(o.order_kind,'INSTALL') NOT IN ('RENEWAL','CONSIGNMENT')
                      AND (COALESCE(o.seller_record_id, cu.seller_id)=s.id OR (o.seller_record_id IS NULL AND (o.sale_source LIKE '%'||s.code||'%' OR o.sale_source LIKE '%'||s.full_name||'%'))))
                   + (SELECT COALESCE(SUM(il.quantity),0) FROM invoices i JOIN invoice_lines il ON il.invoice_id=i.id JOIN products p ON p.id=il.product_id JOIN customers cu ON cu.id=i.customer_id
                      WHERE i.deleted_at IS NULL AND il.deleted_at IS NULL AND i.invoice_type='SALE' AND i.v7_order_id IS NULL AND i.invoice_no NOT LIKE 'HD-KH%' AND p.is_serialized=1 AND i.status<>'VOID' AND cu.seller_id=s.id) AS dev_qty,
                   (SELECT COUNT(*) FROM renewals r JOIN activations a ON a.id=r.activation_id
                    WHERE r.deleted_at IS NULL AND a.deleted_at IS NULL
                      AND (r.seller_id=s.id OR (r.seller_id IS NULL AND (r.seller_name LIKE '%'||s.code||'%' OR r.seller_name LIKE '%'||s.full_name||'%')))) AS ren_cnt
            FROM v7_sellers s WHERE s.deleted_at IS NULL",
            r => (Id: L(r, 0), Code: S(r, 1), Name: S(r, 2), OrderRate: L(r, 3), RenRate: L(r, 4), DevQty: L(r, 5), RenCnt: L(r, 6)));

        foreach (var s in sellers)
        {
            var openCommInvs = QueryTx(c, t, @"SELECT id FROM invoices
                WHERE invoice_type='COMMISSION' AND status='OPEN' AND is_locked=0 AND deleted_at IS NULL
                  AND (notes LIKE '%'||$code||'%' OR notes LIKE '%'||$name||'%')",
                r => L(r, 0), ("$code", s.Code), ("$name", s.Name));
            if (openCommInvs.Count == 1)
            {
                var est = s.DevQty * s.OrderRate + s.RenCnt * s.RenRate;
                var invId = openCommInvs[0];
                var desc = $"Chi hoa hồng cuối kỳ cho NV bán hàng {s.Name} ({s.Code}): {s.DevQty} thiết bị hoàn thành + {s.RenCnt} lượt gia hạn.";
                Exec(c, t, "UPDATE invoices SET amount_vnd=$amt, notes=$notes WHERE id=$id",
                    ("$amt", est), ("$notes", $"{s.Name} ({s.Code}) — {desc}"), ("$id", invId));
                Exec(c, t, "UPDATE invoice_lines SET description=$desc, quantity=1, unit_price_vnd=$amt WHERE invoice_id=$id AND deleted_at IS NULL",
                    ("$desc", desc), ("$amt", est), ("$id", invId));
            }
        }
    }

    private static string FormatSingleImeiAndPlate(string? imei, string? plate, bool isSerialized = true)
    {
        var im = (imei ?? "").Trim();
        if (im is "KHÔNG-IMEI") im = "";
        var pl = (plate ?? "").Trim();
        if (im == "CHỜ-NHẬP-IMEI")
            return !string.IsNullOrWhiteSpace(pl) ? $"Chưa nhập IMEI · BS: {pl}" : "Chưa nhập IMEI";
        if (!string.IsNullOrWhiteSpace(im) && !string.IsNullOrWhiteSpace(pl))
            return $"{im} · BS: {pl}";
        if (!string.IsNullOrWhiteSpace(im))
            return im;
        if (!string.IsNullOrWhiteSpace(pl))
            return isSerialized ? $"Chưa nhập IMEI · BS: {pl}" : $"BS: {pl}";
        return isSerialized ? "Chưa nhập IMEI" : "";
    }

    public List<InvoiceVm> Invoices()
    {
        using var c = Open();
        var allLines = Query(c, @"SELECT l.id,l.invoice_id,l.description,COALESCE(p.sku,''),l.quantity,l.unit_price_vnd
            FROM invoice_lines l LEFT JOIN products p ON p.id=l.product_id
            WHERE l.deleted_at IS NULL ORDER BY l.id",
            r => new InvoiceLineVm(L(r,0),L(r,1),S(r,2),S(r,3),L(r,4),L(r,5)))
            .GroupBy(x => x.InvoiceId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var orderLinesByOrder = Query(c, @"SELECT l.order_id, COALESCE(p.sku,''), COALESCE(p.is_serialized,0),
                COALESCE(l.imei,''), COALESCE(l.plate_no,''), COALESCE(l.vin_no,''),
                COALESCE(a.activated_at,''), COALESCE(a.expires_at,''), COALESCE(a.notes,'')
            FROM v7_order_lines l
            JOIN products p ON p.id=l.product_id
            LEFT JOIN activations a ON a.id=l.activation_id AND a.deleted_at IS NULL
            WHERE l.deleted_at IS NULL
            ORDER BY l.order_id ASC, l.id ASC",
            r => (
                OrderId: L(r, 0),
                Sku: S(r, 1),
                IsSerialized: L(r, 2) == 1,
                Imei: S(r, 3),
                Plate: S(r, 4),
                Vin: S(r, 5),
                ActAt: S(r, 6),
                ExpAt: S(r, 7),
                DevNotes: S(r, 8)))
            .GroupBy(x => x.OrderId)
            .ToDictionary(g => g.Key, g => g.ToList());

        return Query(c, @"SELECT i.id,i.invoice_no,i.invoice_type,
          CASE
            WHEN c.id IS NOT NULL THEN CASE WHEN COALESCE(c.representative_name,'')<>'' THEN c.name || ' (ĐD: ' || c.representative_name || ')' ELSE c.name END
            WHEN s.id IS NOT NULL THEN s.name
            WHEN COALESCE(o.installer,'')<>'' THEN o.installer
            WHEN COALESCE(i.notes,'')<>'' THEN CASE WHEN INSTR(i.notes, ' — ') > 0 THEN SUBSTR(i.notes, 1, INSTR(i.notes, ' — ') - 1) ELSE i.notes END
            ELSE '-'
          END AS partner_name,
          i.amount_vnd,CASE WHEN i.status='PAID' THEN i.amount_vnd ELSE COALESCE(pa.paid,0)+COALESCE(i.offset_vnd,0) END,i.status,
          CASE
            WHEN length(trim(COALESCE(i.issued_at,''))) > 10 THEN replace(substr(trim(i.issued_at),1,19),'T',' ')
            WHEN o.completed_at IS NOT NULL AND substr(datetime(o.completed_at,'+7 hours'),1,10)=trim(i.issued_at)
              THEN datetime(o.completed_at,'+7 hours')
            WHEN i.created_at IS NOT NULL AND substr(datetime(replace(substr(i.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(i.issued_at)
              THEN datetime(replace(substr(i.created_at,1,19),'T',' '),'+7 hours')
            WHEN i.invoice_no LIKE 'HD-KH%' OR i.invoice_no LIKE 'CL-KT%'
              THEN trim(i.issued_at) || ' 23:59:59'
            ELSE trim(COALESCE(i.issued_at,'')) || ' 00:00:00'
          END AS resolved_issued_at,
          i.due_at,
          CASE
            WHEN i.renewal_id IS NOT NULL AND rp.id IS NOT NULL AND INSTR(COALESCE(i.notes,''), 'Thiết bị:') = 0
              THEN 'Thiết bị: ' || COALESCE(NULLIF(ra.device_type_label,''), CASE WHEN rp.sku='SP000001' THEN 'XANHGPS' WHEN rp.sku='DX00002' THEN 'NASA-4G-21000' WHEN rp.sku='DX00003' THEN 'TG2000' ELSE rp.name END, rp.sku)
                   || ' (IMEI: ' || COALESCE(ru.imei,'') || CASE WHEN COALESCE(ra.plate_no,'')<>'' THEN ' · Biển số: ' || ra.plate_no ELSE '' END || ') · ' || COALESCE(i.notes,'')
            ELSE COALESCE(i.notes,'')
          END,
          COALESCE(o.code,
            CASE WHEN i.renewal_id IS NOT NULL THEN 'GH#'||i.renewal_id || CASE WHEN rp.id IS NOT NULL THEN ' · ' || COALESCE(NULLIF(ra.device_type_label,''), CASE WHEN rp.sku='SP000001' THEN 'XANHGPS' WHEN rp.sku='DX00002' THEN 'NASA-4G-21000' WHEN rp.sku='DX00003' THEN 'TG2000' ELSE rp.name END, rp.sku) ELSE '' END ELSE '' END,
            ''),
          CASE WHEN i.is_locked=1 OR COALESCE(r.is_locked,0)=1 THEN 1 ELSE 0 END,
          COALESCE(i.locked_at, r.locked_at, ''),
          i.renewal_id,
          COALESCE(o.id, 0),
          COALESCE(o.imei, ''),
          COALESCE(o.plate_no, ''),
          COALESCE(o.contact_name, ''),
          COALESCE(o.install_address, ''),
          COALESCE(o.notes, ''),
          COALESCE(osl.code||' — '||osl.full_name, NULLIF(o.sale_source,''), NULLIF(c.source_name,''), ''),
          COALESCE(o.activated_at, ''),
          COALESCE(o.duration_months, 12),
          COALESCE(ru.imei, ''),
          COALESCE(ra.plate_no, ''),
          COALESCE(i.offset_vnd, 0),
          COALESCE(pa.paid, 0)
          FROM invoices i
          LEFT JOIN customers c ON c.id=i.customer_id
          LEFT JOIN suppliers s ON s.id=i.supplier_id
          LEFT JOIN v7_orders o ON o.id=i.v7_order_id
          LEFT JOIN v7_sellers osl ON osl.id=COALESCE(o.seller_record_id, c.seller_id)
          LEFT JOIN renewals r ON r.id=i.renewal_id AND r.deleted_at IS NULL
          LEFT JOIN activations ra ON ra.id=r.activation_id
          LEFT JOIN stock_units ru ON ru.id=ra.stock_unit_id
          LEFT JOIN products rp ON rp.id=ra.product_id
          LEFT JOIN (SELECT invoice_id,SUM(allocated_vnd) AS paid FROM payment_allocations WHERE deleted_at IS NULL GROUP BY invoice_id) pa ON pa.invoice_id=i.id
          WHERE i.deleted_at IS NULL
          ORDER BY resolved_issued_at DESC, i.id DESC",
          r => {
              var id = L(r, 0);
              var invCode = S(r, 1);
              var invType = S(r, 2);
              var partner = S(r, 3);
              var amt = L(r, 4);
              var paid = L(r, 5);
              var status = S(r, 6);
              var issuedAt = S(r, 7);
              var dueAt = S(r, 8);
              var baseNotes = S(r, 9);
              var refCode = S(r, 10);
              var isLocked = L(r, 11) == 1;
              var lockedAt = S(r, 12);
              long? renewalId = r.IsDBNull(13) ? null : L(r, 13);
              var ordId = L(r, 14);
              var ordImei = S(r, 15);
              var ordPlate = S(r, 16);
              var ordContact = S(r, 17);
              var ordAddress = S(r, 18);
              var ordNotes = S(r, 19);
              var ordSeller = S(r, 20);
              var ordActAt = S(r, 21);
              var ordDur = (int)L(r, 22);
              var renImei = S(r, 23);
              var renPlate = S(r, 24);
              var offsetVnd = L(r, 25);
              var allocPaidVnd = L(r, 26);

              var lines = allLines.TryGetValue(id, out var list) ? list.ToList() : [];
              string combinedImeiPlate = "";

              if (invType == "PURCHASE" && ordId > 0 && lines.Count > 0)
              {
                  // Đối với chứng từ công nợ gia hạn NCC (GNCC-...), tách đúng danh sách IMEI/BSX của riêng NCC đó từ dòng chi tiết hóa đơn
                  var parsedSupDetails = lines
                      .Select(l => l.Parsed.DetailNote.Replace("IMEI: ", "", StringComparison.OrdinalIgnoreCase).Replace("BSX:", "BS:", StringComparison.OrdinalIgnoreCase).Trim())
                      .Where(s => !string.IsNullOrWhiteSpace(s))
                      .ToList();
                  if (parsedSupDetails.Count == 1)
                      combinedImeiPlate = parsedSupDetails[0];
                  else if (parsedSupDetails.Count > 1)
                      combinedImeiPlate = string.Join("\n", parsedSupDetails.Select((d, idx) => $"{idx + 1}. {d}"));
                  if (!string.IsNullOrWhiteSpace(ordNotes) && !baseNotes.Contains(ordNotes, StringComparison.OrdinalIgnoreCase))
                      baseNotes = string.IsNullOrWhiteSpace(baseNotes) ? ordNotes.Trim() : $"{baseNotes.Trim()} · Ghi chú: {ordNotes.Trim()}";
              }
              else if (ordId > 0 && orderLinesByOrder.TryGetValue(ordId, out var oLines))
              {
                  var vehLines = oLines
                      .Where(x => x.IsSerialized || !string.IsNullOrWhiteSpace(x.Imei) || !string.IsNullOrWhiteSpace(x.Plate))
                      .ToList();
                  if (vehLines.Count == 1)
                      combinedImeiPlate = FormatSingleImeiAndPlate(vehLines[0].Imei, vehLines[0].Plate, vehLines[0].IsSerialized);
                  else if (vehLines.Count > 1)
                      combinedImeiPlate = string.Join("\n", vehLines.Select((v, idx) => $"{idx + 1}. {FormatSingleImeiAndPlate(v.Imei, v.Plate, v.IsSerialized)}"));
                  else if (!string.IsNullOrWhiteSpace(ordImei) || !string.IsNullOrWhiteSpace(ordPlate))
                      combinedImeiPlate = FormatSingleImeiAndPlate(ordImei, ordPlate, false);

                  // Bổ sung thông tin IMEI & Biển số vào dòng Chi tiết mặt hàng của hóa đơn Đơn lắp đặt / Thương mại (SALE) đồng nhất với Đơn gia hạn (GH7)
                  if (invType == "SALE" && vehLines.Count > 0 && lines.Count > 0)
                  {
                      for (var li = 0; li < lines.Count; li++)
                      {
                          var curLn = lines[li];
                          if (curLn.Description.Contains("IMEI:", StringComparison.OrdinalIgnoreCase)
                              || curLn.Description.Contains(" · BS:", StringComparison.OrdinalIgnoreCase)
                              || curLn.Description.Contains(" — ", StringComparison.Ordinal))
                              continue;

                          var matchedVeh = !string.IsNullOrWhiteSpace(curLn.ProductSku)
                              ? vehLines.Where(v => string.Equals(v.Sku, curLn.ProductSku, StringComparison.OrdinalIgnoreCase)).ToList()
                              : [];
                          if (matchedVeh.Count == 0 && lines.Count == 1)
                              matchedVeh = vehLines;

                          if (matchedVeh.Count > 0)
                          {
                              var vehText = string.Join("; ", matchedVeh.Select(v =>
                              {
                                  var im = v.Imei.Trim();
                                  var pl = v.Plate.Trim();
                                  if (!string.IsNullOrWhiteSpace(im) && !string.IsNullOrWhiteSpace(pl))
                                      return $"IMEI: {im} · BS: {pl}";
                                  if (!string.IsNullOrWhiteSpace(im))
                                      return $"IMEI: {im}";
                                  if (!string.IsNullOrWhiteSpace(pl))
                                      return $"Chưa nhập IMEI · BS: {pl}";
                                  return "Chưa nhập IMEI";
                              }));
                              lines[li] = curLn with { Description = $"{curLn.Description} — {vehText}" };
                          }
                      }
                  }

                  // Bổ sung đầy đủ Thiết bị (IMEI & Biển số), Hạn, Chủ xe, Địa chỉ, NV bán hàng và đặc biệt là Ghi chú đơn lắp đặt (o.notes) vào cột Ghi chú của chứng từ
                  if (invType is "SALE" or "SERVICE")
                  {
                      var segs = new List<string>();
                      if (!string.IsNullOrWhiteSpace(baseNotes))
                          segs.Add(baseNotes.Trim());

                      if (vehLines.Count > 0)
                      {
                          var inlineVeh = string.Join("; ", vehLines.Select(v => FormatSingleImeiAndPlate(v.Imei, v.Plate, v.IsSerialized)));
                          var firstAct = vehLines.Select(v => v.ActAt).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a));
                          if (string.IsNullOrWhiteSpace(firstAct)) firstAct = ordActAt;
                          var firstExp = vehLines.Select(v => v.ExpAt).FirstOrDefault(e => !string.IsNullOrWhiteSpace(e));
                          if (string.IsNullOrWhiteSpace(firstExp) && DateTime.TryParse(firstAct, out var pAct))
                              firstExp = pAct.AddMonths(ordDur > 0 ? ordDur : 12).ToString("yyyy-MM-dd");
                          var expSeg = !string.IsNullOrWhiteSpace(firstAct) && !string.IsNullOrWhiteSpace(firstExp)
                              ? $" (Hạn: {firstAct} → {firstExp})"
                              : "";
                          if (!string.IsNullOrWhiteSpace(inlineVeh) && !baseNotes.Contains(inlineVeh, StringComparison.OrdinalIgnoreCase))
                              segs.Add($"Thiết bị: {inlineVeh}{expSeg}");
                      }

                      if (!string.IsNullOrWhiteSpace(ordContact) && !baseNotes.Contains(ordContact, StringComparison.OrdinalIgnoreCase))
                          segs.Add($"Chủ xe/KH: {ordContact.Trim()}");
                      if (!string.IsNullOrWhiteSpace(ordAddress) && !baseNotes.Contains(ordAddress, StringComparison.OrdinalIgnoreCase))
                          segs.Add($"Đ/c: {ordAddress.Trim()}");
                      if (!string.IsNullOrWhiteSpace(ordSeller) && !baseNotes.Contains(ordSeller, StringComparison.OrdinalIgnoreCase))
                          segs.Add($"NV bán hàng: {ordSeller.Trim()}");
                      if (!string.IsNullOrWhiteSpace(ordNotes) && !baseNotes.Contains(ordNotes, StringComparison.OrdinalIgnoreCase))
                          segs.Add($"Ghi chú: {ordNotes.Trim()}");

                      foreach (var dvNote in vehLines.Select(v => v.DevNotes).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase))
                      {
                          if (!segs.Any(s => s.Contains(dvNote, StringComparison.OrdinalIgnoreCase)))
                              segs.Add($"Ghi chú TB: {dvNote.Trim()}");
                      }

                      baseNotes = string.Join(" · ", segs);
                  }
                  else if (invType == "RENEWAL" && !string.IsNullOrWhiteSpace(ordNotes) && !baseNotes.Contains(ordNotes, StringComparison.OrdinalIgnoreCase))
                  {
                      baseNotes = string.IsNullOrWhiteSpace(baseNotes) ? ordNotes.Trim() : $"{baseNotes.Trim()} · Ghi chú: {ordNotes.Trim()}";
                  }
              }
              else if (!string.IsNullOrWhiteSpace(renImei) || !string.IsNullOrWhiteSpace(renPlate))
              {
                  combinedImeiPlate = FormatSingleImeiAndPlate(renImei, renPlate, true);
              }
              else if (lines.Count > 0)
              {
                  var parsedDetails = lines
                      .Select(l => l.Parsed.DetailNote.Replace("IMEI: ", "", StringComparison.OrdinalIgnoreCase).Replace("BSX:", "BS:", StringComparison.OrdinalIgnoreCase).Trim())
                      .Where(s => !string.IsNullOrWhiteSpace(s))
                      .ToList();
                  if (parsedDetails.Count == 1)
                      combinedImeiPlate = parsedDetails[0];
                  else if (parsedDetails.Count > 1)
                      combinedImeiPlate = string.Join("\n", parsedDetails.Select((d, idx) => $"{idx + 1}. {d}"));
              }

              return new InvoiceVm(id, invCode, invType, partner, amt, paid, status, issuedAt, dueAt, baseNotes, refCode, lines, isLocked, lockedAt, renewalId, combinedImeiPlate, offsetVnd, allocPaidVnd);
          });
    }

    public List<PaymentRowVm> Payments()
    {
        using var c = Open();
        var raw = Query(c, @"SELECT p.id,p.payment_no,p.direction,p.method,
          CASE WHEN (SELECT COUNT(*) FROM payment_allocations pa2 WHERE pa2.payment_id=p.id AND pa2.deleted_at IS NULL) > 1
               THEN COALESCE(pa.allocated_vnd, p.amount_vnd)
               ELSE p.amount_vnd END,
          COALESCE(i.invoice_no, NULLIF(p.reference_doc,''), ec.code, '—'),
          COALESCE(i.invoice_type,
            CASE
              WHEN p.direction='IN' THEN 'SALE'
              WHEN ec.code='CHI_NCC' OR p.supplier_id IS NOT NULL THEN 'PURCHASE'
              WHEN ec.code='CHI_CONG_LAP' THEN 'SERVICE'
              WHEN ec.code='CHI_HOA_HONG' THEN 'COMMISSION'
              ELSE 'EXPENSE'
            END),
          CASE
            WHEN COALESCE(p.payee_name,'')<>'' THEN p.payee_name
            WHEN c.id IS NOT NULL THEN c.name
            WHEN s.id IS NOT NULL THEN s.name
            WHEN ps.id IS NOT NULL THEN ps.name
            WHEN pc.id IS NOT NULL THEN pc.name
            WHEN psl.id IS NOT NULL THEN psl.code || ' — ' || psl.full_name
            WHEN pe.id IS NOT NULL THEN pe.full_name
            WHEN COALESCE(o.installer,'')<>'' THEN o.installer
            WHEN COALESCE(i.notes,'')<>'' THEN CASE WHEN INSTR(i.notes, ' — ') > 0 THEN SUBSTR(i.notes, 1, INSTR(i.notes, ' — ') - 1) ELSE i.notes END
            WHEN COALESCE(p.notes,'')<>'' THEN CASE WHEN INSTR(p.notes, ' — ') > 0 THEN SUBSTR(p.notes, 1, INSTR(p.notes, ' — ') - 1) ELSE p.notes END
            ELSE '-'
          END,
          CASE
            WHEN length(trim(COALESCE(p.paid_at,''))) > 10 THEN replace(substr(trim(p.paid_at),1,19),'T',' ')
            WHEN p.created_at IS NOT NULL AND substr(datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(p.paid_at)
              THEN datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours')
            ELSE trim(COALESCE(p.paid_at,'')) || ' 00:00:00'
          END AS resolved_paid_at,
          COALESCE(NULLIF(p.notes,''), COALESCE(i.notes,'')),
          i.id,
          CASE WHEN COALESCE(p.is_locked,0)=1 OR COALESCE(i.is_locked,0)=1 THEN 1 ELSE 0 END,
          ec.id,
          COALESCE(ec.name, '')
          FROM payments p
          LEFT JOIN payment_allocations pa ON pa.payment_id=p.id AND pa.deleted_at IS NULL
          LEFT JOIN invoices i ON i.id=pa.invoice_id AND i.deleted_at IS NULL
          LEFT JOIN customers c ON c.id=i.customer_id
          LEFT JOIN suppliers s ON s.id=i.supplier_id
          LEFT JOIN v7_orders o ON o.id=COALESCE(i.v7_order_id, p.v7_order_id)
          LEFT JOIN expense_categories ec ON ec.id=p.expense_category_id
          LEFT JOIN suppliers ps ON ps.id=p.supplier_id
          LEFT JOIN customers pc ON pc.id=p.customer_id
          LEFT JOIN v7_sellers psl ON psl.id=p.seller_id
          LEFT JOIN employees pe ON pe.id=p.employee_id
          WHERE p.deleted_at IS NULL
          ORDER BY resolved_paid_at ASC, p.id ASC, COALESCE(pa.id,0) ASC",
          r => (Id: L(r,0), No: S(r,1), Dir: S(r,2), Method: S(r,3), Amt: L(r,4), InvNo: S(r,5), InvType: S(r,6), Partner: S(r,7), PaidAt: S(r,8), Notes: S(r,9), InvId: r.IsDBNull(10)?(long?)null:L(r,10), Locked: L(r,11)==1, CatId: r.IsDBNull(12)?(long?)null:L(r,12), CatName: S(r,13)));

        long runningCash = 0, runningBank = 0, runningTotal = 0;
        var result = new List<PaymentRowVm>(raw.Count);
        foreach (var row in raw)
        {
            var signed = row.Dir == "IN" ? row.Amt : -row.Amt;
            runningTotal += signed;
            if (row.Method == "CASH") runningCash += signed;
            else runningBank += signed;
            var methodBal = row.Method == "CASH" ? runningCash : runningBank;
            result.Add(new PaymentRowVm(row.Id, row.No, row.Dir, row.Method, row.Amt, row.InvNo, row.InvType, row.Partner, row.PaidAt, row.Notes, methodBal, runningTotal, row.InvId, row.Locked, row.CatId, row.CatName));
        }
        result.Reverse();
        return result;
    }

    public CashBookSummaryVm CashBookSummary() => ComputeCashBookSummary(Payments());

    public static CashBookSummaryVm ComputeCashBookSummary(IEnumerable<PaymentRowVm> sourceRows)
    {
        var rows = sourceRows as IReadOnlyList<PaymentRowVm> ?? sourceRows.ToList();
        var cashIn = rows.Where(x => x.Method == "CASH" && x.Direction == "IN").Sum(x => x.Amount);
        var cashOut = rows.Where(x => x.Method == "CASH" && x.Direction == "OUT").Sum(x => x.Amount);
        var bankIn = rows.Where(x => x.Method == "BANK" && x.Direction == "IN").Sum(x => x.Amount);
        var bankOut = rows.Where(x => x.Method == "BANK" && x.Direction == "OUT").Sum(x => x.Amount);
        var totalIn = cashIn + bankIn;
        var totalOut = cashOut + bankOut;
        var custIn = rows.Where(x => x.Direction == "IN").Sum(x => x.Amount);
        var supOut = rows.Where(x => x.Direction == "OUT" && x.InvoiceType is "PURCHASE" or "SUPPLIER").Sum(x => x.Amount);
        var otherOut = rows.Where(x => x.Direction == "OUT" && x.InvoiceType is not ("PURCHASE" or "SUPPLIER")).Sum(x => x.Amount);
        return new CashBookSummaryVm(
            totalIn,
            totalOut,
            totalIn - totalOut,
            cashIn,
            cashOut,
            cashIn - cashOut,
            bankIn,
            bankOut,
            bankIn - bankOut,
            custIn,
            supOut,
            otherOut);
    }

    public List<PartnerDebtSummaryVm> PartnerDebtSummaries(DateTime? from = null, DateTime? to = null)
    {
        var allValidInvs = Invoices().Where(x => x.Status != "VOID").ToList();
        var invs = (from.HasValue || to.HasValue)
            ? allValidInvs.Where(x => x.MatchesRange(from, to)).ToList()
            : allValidInvs;
        var sellers = SellerPeriodStats(from, to);
        var list = new List<PartnerDebtSummaryVm>();

        static DateTime ResolveCarryCutoff(string periodKey, DateTime? rangeFrom)
        {
            var pStart = DateTime.MinValue;
            if (!string.IsNullOrWhiteSpace(periodKey) && periodKey.Length >= 7 &&
                int.TryParse(periodKey[..4], out var py) && int.TryParse(periodKey[5..7], out var pm) && pm is >= 1 and <= 12)
            {
                pStart = new DateTime(py, pm, 1, 0, 0, 0);
            }
            return rangeFrom.HasValue && rangeFrom.Value > pStart ? rangeFrom.Value : pStart;
        }

        // 1. Công nợ Nhà cung cấp (Nhập hàng) — tách riêng theo từng Kỳ Tháng/Năm
        var allSupInvs = allValidInvs.Where(x => x.Type is "PURCHASE" or "SUPPLIER").ToList();
        var supInvs = invs.Where(x => x.Type is "PURCHASE" or "SUPPLIER").ToList();
        foreach (var g in supInvs
            .GroupBy(x => (x.PeriodKey, x.PeriodLabel, Partner: x.Customer))
            .OrderByDescending(g => g.Key.PeriodKey)
            .ThenBy(g => g.Key.Partner))
        {
            var cutoff = ResolveCarryCutoff(g.Key.PeriodKey, from);
            var carryOld = allSupInvs
                .Where(x => string.Equals(x.Customer, g.Key.Partner, StringComparison.OrdinalIgnoreCase)
                         && x.TimestampDt.HasValue && x.TimestampDt.Value < cutoff)
                .Sum(x => x.Balance);
            list.Add(new PartnerDebtSummaryVm(
                "SUPPLIER",
                "1. Công nợ Nhà cung cấp (Nhập hàng)",
                "NCC",
                g.Key.Partner,
                $"Kỳ {g.Key.PeriodLabel} · Nhập hàng & thiết bị từ NCC",
                g.Count(),
                g.Sum(x => x.Total),
                g.Sum(x => x.Paid),
                g.Sum(x => x.Balance),
                g.Key.PeriodKey,
                g.Key.PeriodLabel,
                carryOld));
        }

        // 2. Công nợ Khách hàng (Đơn lắp đặt & Gia hạn) — tách riêng theo từng Kỳ Tháng/Năm + tính Nợ cũ chuyển sang
        var allCustInvs = allValidInvs.Where(x => x.Type is "SALE" or "RENEWAL").ToList();
        var custInvs = invs.Where(x => x.Type is "SALE" or "RENEWAL").ToList();
        foreach (var g in custInvs
            .GroupBy(x => (x.PeriodKey, x.PeriodLabel, Partner: x.Customer))
            .OrderByDescending(g => g.Key.PeriodKey)
            .ThenBy(g => g.Key.Partner))
        {
            var saleCount = g.Count(x => x.Type == "SALE");
            var renCount = g.Count(x => x.Type == "RENEWAL");
            var cutoff = ResolveCarryCutoff(g.Key.PeriodKey, from);
            var carryOld = allCustInvs
                .Where(x => string.Equals(x.Customer, g.Key.Partner, StringComparison.OrdinalIgnoreCase)
                         && x.TimestampDt.HasValue && x.TimestampDt.Value < cutoff)
                .Sum(x => x.Balance);
            list.Add(new PartnerDebtSummaryVm(
                "CUSTOMER",
                "2. Công nợ Khách hàng (Đơn lắp & Gia hạn)",
                "KH",
                g.Key.Partner,
                $"Kỳ {g.Key.PeriodLabel} · Đơn/Bảng kê: {saleCount} · Gia hạn: {renCount}",
                g.Count(),
                g.Sum(x => x.Total),
                g.Sum(x => x.Paid),
                g.Sum(x => x.Balance),
                g.Key.PeriodKey,
                g.Key.PeriodLabel,
                carryOld));
        }

        // 3. Công nợ Sell / Nhân viên bán hàng (Hoa hồng phát sinh vs Đã thanh toán)
        var commInvoices = invs.Where(x => x.Type == "COMMISSION").ToList();
        var refDt = to ?? from ?? VnDateTimeHelper.TodayVn;
        var curYm = refDt.ToString("yyyy-MM");
        var curYmLabel = $"Tháng {refDt.Month:D2}/{refDt.Year}";
        foreach (var s in sellers)
        {
            var matchedComm = commInvoices.Where(i =>
                i.Customer.Contains(s.SellerCode, StringComparison.OrdinalIgnoreCase) ||
                i.Customer.Contains(s.SellerName, StringComparison.OrdinalIgnoreCase) ||
                i.Notes.Contains(s.SellerCode, StringComparison.OrdinalIgnoreCase) ||
                i.Notes.Contains(s.SellerName, StringComparison.OrdinalIgnoreCase)).ToList();

            var invoicedAmt = matchedComm.Sum(x => x.Total);
            var paidAmt = matchedComm.Sum(x => x.Paid);
            var totalIncurred = Math.Max(s.TotalEstimatedCommissionVnd, invoicedAmt);
            var remaining = Math.Max(0, totalIncurred - paidAmt);
            var pKey = matchedComm.FirstOrDefault()?.PeriodKey ?? curYm;
            var pLabel = matchedComm.FirstOrDefault()?.PeriodLabel ?? curYmLabel;

            if (totalIncurred > 0 || matchedComm.Count > 0 || s.CompletedOrderCount > 0 || s.RenewalCount > 0)
            {
                list.Add(new PartnerDebtSummaryVm(
                    "SELLER",
                    "3. Công nợ Nhân viên bán hàng (Hoa hồng)",
                    s.SellerCode,
                    $"{s.SellerName} ({s.SellerCode})",
                    $"{s.Department} · Bán mới: {s.CompletedDeviceQty} TB · Gia hạn: {s.RenewalCount} lượt",
                    matchedComm.Count,
                    totalIncurred,
                    paidAmt,
                    remaining,
                    pKey,
                    pLabel,
                    0));
            }
        }

        // 4. Công nợ Kỹ thuật lắp đặt (Phụ cấp / Công lắp) — tách riêng theo từng Kỳ Tháng/Năm
        var allSrvInvs = allValidInvs.Where(x => x.Type == "SERVICE").ToList();
        var srvInvs = invs.Where(x => x.Type == "SERVICE").ToList();
        foreach (var g in srvInvs
            .GroupBy(x => (x.PeriodKey, x.PeriodLabel, Partner: x.Customer))
            .OrderByDescending(g => g.Key.PeriodKey)
            .ThenBy(g => g.Key.Partner))
        {
            var cutoff = ResolveCarryCutoff(g.Key.PeriodKey, from);
            var carryOld = allSrvInvs
                .Where(x => string.Equals(x.Customer, g.Key.Partner, StringComparison.OrdinalIgnoreCase)
                         && x.TimestampDt.HasValue && x.TimestampDt.Value < cutoff)
                .Sum(x => x.Balance);
            list.Add(new PartnerDebtSummaryVm(
                "TECH",
                "4. Công nợ Kỹ thuật lắp đặt",
                "KT",
                g.Key.Partner,
                $"Kỳ {g.Key.PeriodLabel} · Phụ cấp & công lắp đặt thiết bị",
                g.Count(),
                g.Sum(x => x.Total),
                g.Sum(x => x.Paid),
                g.Sum(x => x.Balance),
                g.Key.PeriodKey,
                g.Key.PeriodLabel,
                carryOld));
        }

        return list
            .OrderByDescending(x => x.PeriodKey)
            .ThenBy(x => x.CategoryCode switch { "CUSTOMER" => 1, "SUPPLIER" => 2, "SELLER" => 3, _ => 4 })
            .ThenBy(x => x.PartnerName)
            .ToList();
    }

    public long RecordDirectCashBookEntry(string direction, string method, string category, long amount, string partnerName, string note, long? invoiceId = null, long? categoryId = null)
    {
        if (direction is not ("IN" or "OUT"))
            throw new InvalidOperationException("Loại phiếu Sổ quỹ phải là Khoản Thu hoặc Khoản Chi.");
        if (method is not ("CASH" or "BANK"))
            throw new InvalidOperationException("Quỹ thanh toán phải là Tiền mặt hoặc Ngân hàng.");
        if (amount <= 0)
            throw new InvalidOperationException("Số tiền phải lớn hơn 0.");

        if (invoiceId is > 0)
        {
            PayInvoice(invoiceId.Value, amount, method, categoryId);
            return invoiceId.Value;
        }

        return Tx((c, t) =>
        {
            var prefix = direction == "IN" ? "PT-" : "PC-";
            var no = prefix + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
            long? expCatId = null;
            string catLabel = "";
            if (categoryId is > 0)
            {
                var catInfo = QueryTx(c, t, "SELECT id, name FROM expense_categories WHERE id=$id AND deleted_at IS NULL",
                    r => (Id: L(r, 0), Name: S(r, 1)), ("$id", categoryId.Value)).SingleOrDefault();
                if (catInfo.Id > 0)
                {
                    expCatId = catInfo.Id;
                    catLabel = catInfo.Name;
                }
            }
            if (expCatId is null)
            {
                var catCode = direction == "IN"
                    ? (category == "RENEWAL_DEBT" ? "THU_GIA_HAN" : category == "CUSTOMER_DEBT" ? "THU_DON_LAP" : "THU_KHAC")
                    : category switch
                    {
                        "PURCHASE" or "SUPPLIER_PURCHASE" => "CHI_NCC",
                        "SELLER_COMMISSION" or "COMMISSION" => "CHI_HOA_HONG",
                        "TECH_SERVICE" or "SERVICE" => "CHI_CONG_LAP",
                        _ => "CHI_KHAC"
                    };
                var catInfo = QueryTx(c, t, "SELECT id, name FROM expense_categories WHERE code=$c AND deleted_at IS NULL LIMIT 1",
                    r => (Id: L(r, 0), Name: S(r, 1)), ("$c", catCode)).SingleOrDefault();
                if (catInfo.Id > 0)
                {
                    expCatId = catInfo.Id;
                    catLabel = catInfo.Name;
                }
            }
            if (string.IsNullOrWhiteSpace(catLabel))
                catLabel = direction == "IN" ? "Thu trực tiếp Sổ quỹ" : "Chi trực tiếp Sổ quỹ";

            var cleanPartner = string.IsNullOrWhiteSpace(partnerName) ? "Đối tác" : partnerName.Trim();
            var fullNote = string.IsNullOrWhiteSpace(note) ? $"{catLabel} — {cleanPartner}" : note.Trim();
            long? resolvedEmpId = null;
            if (!string.IsNullOrWhiteSpace(partnerName))
            {
                var matchedEmp = N(c, t, @"SELECT COALESCE((SELECT id FROM employees
                    WHERE deleted_at IS NULL
                      AND (LOWER(TRIM(full_name))=LOWER(TRIM($p)) OR LOWER(TRIM(code))=LOWER(TRIM($p)))
                    ORDER BY id ASC LIMIT 1), 0)", ("$p", cleanPartner));
                if (matchedEmp > 0) resolvedEmpId = matchedEmp;
            }
            Exec(c, t, "INSERT INTO payments(payment_no,direction,paid_at,method,amount_vnd,notes,expense_category_id,employee_id,payee_name) VALUES($n,$d,datetime('now','+7 hours'),$m,$a,$note,$cat,$emp,$payee)",
                ("$n", no), ("$d", direction), ("$m", method), ("$a", amount), ("$note", fullNote), ("$cat", expCatId), ("$emp", resolvedEmpId), ("$payee", cleanPartner));
            var pid = N(c, t, "SELECT last_insert_rowid()");
            Log(c, t, "CASHBOOK", "PAYMENT", pid, $"{no} ({direction}/{method}): {amount:N0} VND - {fullNote}");
            return pid;
        });
    }

    public long CreateCustomInvoice(string invoiceType, long? customerId, long? supplierId, string partnerLabel, string description, long? productId, long quantity, long unitPriceVnd, string dueAt, string? issuedAt = null)
    {
        if (invoiceType is not ("PURCHASE" or "SALE" or "RENEWAL" or "SERVICE" or "COMMISSION"))
            throw new InvalidOperationException("Loại chứng từ công nợ không hợp lệ.");
        if (quantity <= 0 || unitPriceVnd <= 0)
            throw new InvalidOperationException("Số lượng và đơn giá phải lớn hơn 0.");
        if (string.IsNullOrWhiteSpace(description))
            throw new InvalidOperationException("Vui lòng nhập nội dung / diễn giải chứng từ.");

        var prefix = invoiceType switch
        {
            "PURCHASE" => "NK-",
            "SALE" => "HD-",
            "RENEWAL" => "GH-",
            "SERVICE" => "CL-",
            "COMMISSION" => "HH-",
            _ => "CT-"
        };
        var total = quantity * unitPriceVnd;
        string issued;
        if (string.IsNullOrWhiteSpace(issuedAt))
        {
            issued = VnDateTimeHelper.NowSql();
        }
        else if (VnDateTimeHelper.TryParseUserFilterInput(issuedAt, false, out var parsedIssued, out _))
        {
            // Nếu chỉ nhập ngày (00:00:00) thì gắn giờ thực tế hiện tại giờ VN
            var rawTrim = issuedAt.Trim();
            if (rawTrim.Length <= 10)
                parsedIssued = parsedIssued.Date + VnDateTimeHelper.NowVn.TimeOfDay;
            issued = parsedIssued.ToString(VnDateTimeHelper.SqlFormat, CultureInfo.InvariantCulture);
        }
        else
        {
            issued = issuedAt.Trim();
        }
        var due = string.IsNullOrWhiteSpace(dueAt) ? VnDateTimeHelper.TodayVn.AddDays(15).ToString("yyyy-MM-dd") : dueAt.Trim();
        var noteText = string.IsNullOrWhiteSpace(partnerLabel) ? description.Trim() : $"{partnerLabel.Trim()} — {description.Trim()}";

        return Tx((c,t) => {
            var invNo = prefix + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
            Exec(c,t,@"INSERT INTO invoices(invoice_no,invoice_type,customer_id,supplier_id,issued_at,due_at,amount_vnd,notes)
                VALUES($no,$type,$cust,$sup,$issued,$due,$amt,$note)",
                ("$no",invNo),("$type",invoiceType),
                ("$cust",customerId is > 0 ? customerId : null),
                ("$sup",supplierId is > 0 ? supplierId : null),
                ("$issued",issued),("$due",due),("$amt",total),("$note",noteText));
            var invId = N(c,t,"SELECT last_insert_rowid()");
            Exec(c,t,"INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,$q,$u)",
                ("$i",invId),("$d",description.Trim()),("$p",productId is > 0 ? productId : null),("$q",quantity),("$u",unitPriceVnd));
            Log(c,t,"CREATE","INVOICE",invId,$"{invNo} ({invoiceType}): {total:N0} VND");
            return invId;
        });
    }

    private static void InsertPayment(SqliteConnection c, SqliteTransaction t, long invoiceId, long amount, string method, long? categoryId = null)
    {
        var invMeta = QueryTx(c, t, @"SELECT i.invoice_type, i.invoice_no, i.supplier_id, i.customer_id, i.v7_order_id,
                COALESCE(cu.name, s.name, o.installer, CASE WHEN INSTR(i.notes,' — ')>0 THEN SUBSTR(i.notes,1,INSTR(i.notes,' — ')-1) ELSE i.notes END, ''),
                o.installer_employee_id
            FROM invoices i
            LEFT JOIN customers cu ON cu.id=i.customer_id
            LEFT JOIN suppliers s ON s.id=i.supplier_id
            LEFT JOIN v7_orders o ON o.id=i.v7_order_id
            WHERE i.id=$id",
            r => (Type: S(r, 0), No: S(r, 1), SupId: r.IsDBNull(2) ? (long?)null : L(r, 2), CustId: r.IsDBNull(3) ? (long?)null : L(r, 3), OrdId: r.IsDBNull(4) ? (long?)null : L(r, 4), Payee: S(r, 5), EmpId: r.IsDBNull(6) ? (long?)null : L(r, 6)),
            ("$id", invoiceId)).Single();
        var invoiceType = invMeta.Type;
        var direction = invoiceType is "SALE" or "RENEWAL" ? "IN" : "OUT";
        var prefix = direction == "IN" ? "PT-" : "PC-";
        var no = prefix + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        long? expCatId = categoryId is > 0 ? categoryId : null;
        if (expCatId is null)
        {
            var catCode = direction == "IN"
                ? (invoiceType == "RENEWAL" ? "THU_GIA_HAN" : "THU_DON_LAP")
                : invoiceType switch
                {
                    "PURCHASE" or "SUPPLIER" => "CHI_NCC",
                    "SERVICE" => "CHI_CONG_LAP",
                    "COMMISSION" => "CHI_HOA_HONG",
                    _ => "CHI_KHAC"
                };
            var cid = N(c, t, "SELECT COALESCE((SELECT id FROM expense_categories WHERE code=$c LIMIT 1), 0)", ("$c", catCode));
            if (cid > 0) expCatId = cid;
        }
        var payNote = direction == "OUT" ? $"Chi thanh toán chứng từ {invMeta.No}" : $"Thu thanh toán chứng từ {invMeta.No}";
        Exec(c, t, @"INSERT INTO payments(payment_no,direction,paid_at,method,amount_vnd,notes,expense_category_id,supplier_id,customer_id,v7_order_id,employee_id,payee_name,reference_doc)
            VALUES($n,$d,datetime('now','+7 hours'),$m,$a,$note,$cat,$sup,$cust,$ord,$emp,$payee,$ref)",
            ("$n", no), ("$d", direction), ("$m", method), ("$a", amount), ("$note", payNote),
            ("$cat", expCatId), ("$sup", invMeta.SupId), ("$cust", invMeta.CustId),
            ("$ord", invMeta.OrdId), ("$emp", direction == "OUT" ? invMeta.EmpId : null),
            ("$payee", invMeta.Payee), ("$ref", invMeta.No));
        var paymentId = N(c,t,"SELECT last_insert_rowid()");
        Exec(c,t,"INSERT INTO payment_allocations(payment_id,invoice_id,allocated_vnd) VALUES($p,$i,$a)",
          ("$p",paymentId),("$i",invoiceId),("$a",amount));
        var balance = N(c,t,@"SELECT i.amount_vnd - COALESCE(i.offset_vnd,0) - (SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=i.id AND deleted_at IS NULL)
              FROM invoices i WHERE i.id=$id",("$id",invoiceId));
        Exec(c,t,"UPDATE invoices SET status=$s WHERE id=$id",
           ("$s", balance <= 0 ? "PAID" : "PARTIAL"),("$id",invoiceId));
    }

    public void PayInvoice(long invoiceId, long amount, string method, long? categoryId = null)
    {
        if (amount <= 0 || !(new[]{"CASH","BANK"}).Contains(method)) throw new InvalidOperationException("Số tiền và phương thức không hợp lệ.");
        Tx((c,t) => {
            var inv = QueryTx(c,t,@"SELECT CASE WHEN i.status='PAID' THEN 0 ELSE i.amount_vnd-COALESCE(i.offset_vnd,0)-COALESCE((SELECT SUM(allocated_vnd) FROM payment_allocations WHERE invoice_id=i.id AND deleted_at IS NULL),0) END,i.status
              FROM invoices i WHERE i.id=$id AND i.deleted_at IS NULL", r => (Balance:L(r,0),Status:S(r,1)),("$id",invoiceId)).SingleOrDefault();
            if(inv.Balance < amount || inv.Status == "VOID" || inv.Status == "")
                throw new InvalidOperationException("Thanh toán vượt công nợ hoặc chứng từ không hợp lệ.");
            InsertPayment(c,t,invoiceId,amount,method,categoryId);
            Log(c,t,"PAYMENT","INVOICE",invoiceId,$"{amount} VND qua {method}");
            return 0;
        });
    }

    public List<LedgerVm> Ledger()
    {
        using var c = Open();
        return Query(c, @"SELECT tx.id,tx.occurred_at,tx.movement_type,p.sku,u.imei,
          COALESCE(c.name,e.full_name,w.name,'-'),CASE WHEN LOWER(COALESCE(user.username,''))='vanlt_it' THEN 'Hệ thống' ELSE COALESCE(user.display_name,'-') END,
          COALESCE(tx.notes,'')
          FROM inventory_transaction_lines l JOIN inventory_transactions tx ON tx.id=l.transaction_id
          JOIN stock_units u ON u.id=l.stock_unit_id JOIN products p ON p.id=l.product_id
          LEFT JOIN customers c ON c.id=tx.customer_id LEFT JOIN employees e ON e.id=tx.employee_id
          LEFT JOIN warehouses w ON w.id=tx.warehouse_id LEFT JOIN app_users user ON user.id=tx.actor_user_id
          ORDER BY tx.id DESC,l.id DESC LIMIT 200",
          r => new LedgerVm(L(r,0),S(r,1),S(r,2),S(r,3),S(r,4),S(r,5),S(r,6),S(r,7)));
    }

    public List<AuditVm> Audits()
    {
        using var c = Open();
        return Query(c, @"SELECT a.id,a.occurred_at,COALESCE(u.display_name,'Hệ thống'),a.action,a.entity,a.details
          FROM audit_logs a LEFT JOIN app_users u ON u.id=a.actor_user_id
          WHERE LOWER(COALESCE(u.username,''))<>'vanlt_it' AND LOWER(COALESCE(a.details,'')) NOT LIKE '%vanlt_it%'
          ORDER BY a.id DESC LIMIT 300",
          r => new AuditVm(L(r,0),S(r,1),S(r,2),S(r,3),S(r,4),S(r,5)));
    }

    public List<AuditVm> DeviceAuditLogs(long activationId, int limit = 30)
    {
        if (activationId <= 0) return [];
        using var c = Open();
        return Query(c, @"SELECT a.id, a.occurred_at,
                CASE WHEN COALESCE(TRIM(u.display_name),'')<>'' THEN TRIM(u.display_name) || ' (' || u.username || ')'
                     WHEN COALESCE(TRIM(u.username),'')<>'' THEN u.username
                     ELSE 'Hệ thống' END,
                a.action, a.entity, a.details
          FROM audit_logs a
          LEFT JOIN app_users u ON u.id=a.actor_user_id
          WHERE LOWER(COALESCE(u.username,''))<>'vanlt_it'
            AND LOWER(COALESCE(a.details,'')) NOT LIKE '%vanlt_it%'
            AND (
                (a.entity='ACTIVATION' AND a.entity_id=$aid)
                OR (a.entity='RENEWAL' AND a.entity_id IN (SELECT id FROM renewals WHERE activation_id=$aid))
            )
          ORDER BY a.id DESC LIMIT $lim",
          r => new AuditVm(L(r, 0), S(r, 1), S(r, 2), S(r, 3), S(r, 4), S(r, 5)),
          ("$aid", activationId), ("$lim", limit));
    }

    public long ApproxGrossProfit()
    {
        using var c = Open();
        return N(c, null, @"SELECT
         (SELECT COALESCE(SUM(amount_vnd),0) FROM invoices WHERE invoice_type IN ('SALE','RENEWAL') AND status!='VOID' AND deleted_at IS NULL)
         - (
             COALESCE(
               NULLIF((SELECT COALESCE(SUM(l.unit_cost_snapshot_vnd * l.quantity),0) FROM v7_order_lines l JOIN v7_orders o ON o.id=l.order_id WHERE o.status='COMPLETED' AND o.deleted_at IS NULL AND l.deleted_at IS NULL), 0),
               (SELECT COALESCE(SUM(unit_cost_snapshot_vnd),0) FROM v7_orders WHERE status='COMPLETED' AND deleted_at IS NULL),
               0
             )
             + COALESCE(
               (SELECT SUM(il.quantity * COALESCE(p.base_cost_vnd, 0))
                FROM invoices i
                JOIN invoice_lines il ON il.invoice_id=i.id
                LEFT JOIN products p ON p.id=il.product_id
                WHERE i.invoice_type='SALE' AND i.v7_order_id IS NULL AND i.status!='VOID' AND i.deleted_at IS NULL AND il.deleted_at IS NULL),
               0
             )
           )");
    }

    public (int PurchaseCreated, int SaleCreated, int RenewalCreated, int ServiceCreated) ReconcileAccountingData()
    {
        return Tx((c, t) =>
        {
            int purchaseCreated = 0, saleCreated = 0, renewalCreated = 0, serviceCreated = 0;

            // 0. Dọn các chứng từ công nợ PURCHASE phát sinh nhầm từ nguồn "Thiết bị hoàn trả - đã kích hoạt" (HOANTRA) & chuẩn hóa Tồn kho NCC
            CleanupReturnedDevicePurchaseInvoices(c, t);
            SyncSupplierStockDebtBaseline(c, t);
            CustomerDebtOct2026Seeder.EnsureSeeded(c, t, v => ActorId = v, () => ActorId);
            SupplierDebtNasaOct2026Seeder.EnsureSeeded(c, t, v => ActorId = v, () => ActorId);
            SupplierDebtReconcileNov2026Seeder.EnsureSeeded(c, t, v => ActorId = v, () => ActorId);

            // 1A. Đối soát đơn mua hàng PO đã nhận (RECEIVED) nhưng chưa có chứng từ PURCHASE (loại trừ nguồn Thiết bị hoàn trả)
            var missingPos = QueryTx(c, t, @"
                SELECT po.id, po.po_no, po.supplier_id
                FROM purchase_orders po
                JOIN suppliers s ON s.id=po.supplier_id
                LEFT JOIN supplier_groups sg ON sg.id=s.group_id
                WHERE po.status='RECEIVED' AND po.deleted_at IS NULL
                  AND UPPER(COALESCE(sg.code,''))<>'HOANTRA'
                  AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%'
                  AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%'
                  AND NOT EXISTS (
                      SELECT 1 FROM invoices i
                      WHERE i.invoice_type IN ('PURCHASE','SUPPLIER')
                        AND i.supplier_id=po.supplier_id
                        AND i.notes LIKE '%'||po.po_no||'%'
                        AND i.deleted_at IS NULL AND i.status<>'VOID'
                  )",
                r => (Id: L(r, 0), PoNo: S(r, 1), SupId: L(r, 2)));

            foreach (var po in missingPos)
            {
                var poLines = QueryTx(c, t, @"
                    SELECT l.product_id, l.quantity, l.unit_cost_vnd, p.sku||' · '||p.name
                    FROM purchase_order_lines l JOIN products p ON p.id=l.product_id
                    WHERE l.po_id=$po AND l.deleted_at IS NULL",
                    r => (ProdId: L(r, 0), Qty: L(r, 1), Cost: L(r, 2), Label: S(r, 3)),
                    ("$po", po.Id));
                var totalCost = poLines.Sum(x => x.Qty * x.Cost);
                if (totalCost <= 0) continue;
                var invNo = "NK-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                Exec(c, t, @"INSERT INTO invoices(invoice_no,invoice_type,supplier_id,due_at,amount_vnd,notes)
                    VALUES($no,'PURCHASE',$sup,date('now','+30 days'),$amt,$note)",
                    ("$no", invNo), ("$sup", po.SupId), ("$amt", totalCost), ("$note", $"Nhập hàng theo {po.PoNo}"));
                var invId = N(c, t, "SELECT last_insert_rowid()");
                foreach (var ln in poLines)
                {
                    Exec(c, t, @"INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd)
                        VALUES($i,$d,$p,$q,$c)",
                        ("$i", invId), ("$d", $"Nhập kho {po.PoNo}: {ln.Label}"), ("$p", ln.ProdId), ("$q", ln.Qty), ("$c", ln.Cost));
                }
                purchaseCreated++;
            }

            // 1B. Đối soát Tồn kho thực tế hiện tại (stock_units IN_STOCK & quantity_movements tồn kho > 0) chưa có chứng từ PURCHASE
            // Tuyệt đối KHÔNG lấy thiết bị INSTALLED từ danh sách khách hàng và KHÔNG lấy Thiết bị hoàn trả (HOANTRA)
            var pendingPurchaseBySup = new Dictionary<long, List<(long ProductId, string Label, long Qty, long UnitCost)>>();

            var stockBySupProd = QueryTx(c, t, @"
                SELECT u.supplier_id, u.product_id, p.sku||' — '||p.name, COUNT(*) AS stock_qty,
                       COALESCE(
                           NULLIF((SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp WHERE gp.supplier_group_id=s.group_id AND gp.product_id=u.product_id AND gp.deleted_at IS NULL ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1), 0),
                           NULLIF((SELECT gp2.unit_cost_vnd FROM v7_supplier_group_prices gp2 WHERE gp2.product_id=u.product_id AND gp2.deleted_at IS NULL ORDER BY gp2.effective_from DESC, gp2.id DESC LIMIT 1), 0),
                           p.base_cost_vnd,
                           0
                       ) AS unit_cost
                FROM stock_units u
                JOIN suppliers s ON s.id=u.supplier_id
                LEFT JOIN supplier_groups sg ON sg.id=s.group_id
                JOIN products p ON p.id=u.product_id
                WHERE u.deleted_at IS NULL AND p.deleted_at IS NULL AND s.deleted_at IS NULL AND u.supplier_id IS NOT NULL
                  AND u.status IN ('IN_STOCK','CONSIGNED','TECHNICIAN')
                  AND UPPER(COALESCE(sg.code,''))<>'HOANTRA'
                  AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%'
                  AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%'
                  AND NOT EXISTS (
                      SELECT 1 FROM v7_sales_returns sr
                      WHERE sr.stock_unit_id = u.id AND sr.deleted_at IS NULL
                        AND NOT EXISTS (
                            SELECT 1 FROM inventory_transaction_lines tl
                            JOIN inventory_transactions tx ON tx.id = tl.transaction_id
                            WHERE tl.stock_unit_id = u.id AND tx.movement_type = 'RECEIVE' AND tx.deleted_at IS NULL
                        )
                  )
                GROUP BY u.supplier_id, u.product_id",
                r => (SupId: L(r, 0), ProdId: L(r, 1), Label: S(r, 2), StockQty: L(r, 3), UnitCost: L(r, 4)));

            foreach (var prodGroup in stockBySupProd.GroupBy(x => x.ProdId))
            {
                var totalStockForProd = prodGroup.Sum(x => x.StockQty);
                var totalInvoicedForProd = N(c, t, @"
                    SELECT COALESCE(SUM(il.quantity), 0)
                    FROM invoices i JOIN invoice_lines il ON il.invoice_id=i.id
                    WHERE i.invoice_type IN ('PURCHASE','SUPPLIER')
                      AND i.invoice_no NOT LIKE 'NK-NCC%-T__'
                      AND i.invoice_no NOT LIKE 'GNCC-%'
                      AND i.invoice_no NOT LIKE 'LNCC-%'
                      AND i.v7_order_id IS NULL AND i.renewal_id IS NULL
                      AND il.product_id=$prod
                      AND i.deleted_at IS NULL AND il.deleted_at IS NULL AND i.status<>'VOID'",
                    ("$prod", prodGroup.Key));
                var remainingForProd = totalStockForProd - totalInvoicedForProd;
                if (remainingForProd <= 0) continue;

                foreach (var row in prodGroup)
                {
                    if (remainingForProd <= 0) break;
                    var supInvoicedQty = N(c, t, @"
                        SELECT COALESCE(SUM(il.quantity), 0)
                        FROM invoices i JOIN invoice_lines il ON il.invoice_id=i.id
                        WHERE i.invoice_type IN ('PURCHASE','SUPPLIER')
                          AND i.invoice_no NOT LIKE 'NK-NCC%-T__'
                          AND i.invoice_no NOT LIKE 'GNCC-%'
                          AND i.invoice_no NOT LIKE 'LNCC-%'
                          AND i.v7_order_id IS NULL AND i.renewal_id IS NULL
                          AND i.supplier_id=$sup AND il.product_id=$prod
                          AND i.deleted_at IS NULL AND il.deleted_at IS NULL AND i.status<>'VOID'",
                        ("$sup", row.SupId), ("$prod", row.ProdId));
                    var missingQty = Math.Min(remainingForProd, row.StockQty - supInvoicedQty);
                    if (missingQty > 0 && row.UnitCost > 0)
                    {
                        if (!pendingPurchaseBySup.TryGetValue(row.SupId, out var list))
                        {
                            list = [];
                            pendingPurchaseBySup[row.SupId] = list;
                        }
                        list.Add((row.ProdId, $"Tồn kho IMEI: {row.Label}", missingQty, row.UnitCost));
                        remainingForProd -= missingQty;
                    }
                }
            }

            var qtyReceipts = QueryTx(c, t, @"
                SELECT q.product_id, p.sku||' — '||p.name, COALESCE(SUM(q.delta_qty), 0) AS total_stock_qty,
                       COALESCE(
                           (SELECT s.id FROM suppliers s LEFT JOIN supplier_groups sg ON sg.id=s.group_id JOIN v7_supplier_group_prices gp ON gp.supplier_group_id=s.group_id WHERE gp.product_id=q.product_id AND s.deleted_at IS NULL AND gp.deleted_at IS NULL AND UPPER(COALESCE(sg.code,''))<>'HOANTRA' AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%' AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%' ORDER BY gp.effective_from DESC, s.id LIMIT 1),
                           (SELECT s.id FROM suppliers s LEFT JOIN supplier_groups sg ON sg.id=s.group_id WHERE s.deleted_at IS NULL AND UPPER(COALESCE(sg.code,''))<>'HOANTRA' AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%' AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%' ORDER BY s.id LIMIT 1),
                           0
                       ) AS resolved_sup_id,
                       COALESCE(
                           NULLIF((SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp WHERE gp.product_id=q.product_id AND gp.deleted_at IS NULL ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1), 0),
                           p.base_cost_vnd,
                           0
                       ) AS unit_cost
                FROM quantity_movements q
                JOIN products p ON p.id=q.product_id
                JOIN warehouses w ON w.id=q.warehouse_id
                JOIN warehouse_locations l ON l.id=q.location_id
                WHERE q.deleted_at IS NULL AND p.deleted_at IS NULL AND w.deleted_at IS NULL AND p.is_serialized=0
                  AND COALESCE(q.movement_type,'') <> 'ADJUST'
                  AND COALESCE(q.ref_type,'') <> 'SALES_RETURN'
                GROUP BY q.product_id
                HAVING COALESCE(SUM(q.delta_qty), 0) > 0",
                r => (ProdId: L(r, 0), Label: S(r, 1), InQty: L(r, 2), SupId: L(r, 3), UnitCost: L(r, 4)));

            foreach (var row in qtyReceipts)
            {
                if (row.SupId <= 0 || row.UnitCost <= 0) continue;
                var invoicedQty = N(c, t, @"
                    SELECT COALESCE(SUM(il.quantity), 0)
                    FROM invoices i JOIN invoice_lines il ON il.invoice_id=i.id
                    WHERE i.invoice_type IN ('PURCHASE','SUPPLIER')
                      AND i.invoice_no NOT LIKE 'NK-NCC%-T__'
                      AND i.invoice_no NOT LIKE 'GNCC-%'
                      AND i.invoice_no NOT LIKE 'LNCC-%'
                      AND i.v7_order_id IS NULL AND i.renewal_id IS NULL
                      AND il.product_id=$prod
                      AND i.deleted_at IS NULL AND il.deleted_at IS NULL AND i.status<>'VOID'",
                    ("$prod", row.ProdId));
                var missingQty = row.InQty - invoicedQty;
                if (missingQty > 0)
                {
                    if (!pendingPurchaseBySup.TryGetValue(row.SupId, out var list))
                    {
                        list = [];
                        pendingPurchaseBySup[row.SupId] = list;
                    }
                    list.Add((row.ProdId, $"Tồn kho hàng hóa: {row.Label}", missingQty, row.UnitCost));
                }
            }

            foreach (var (supId, lines) in pendingPurchaseBySup)
            {
                var totalAmt = lines.Sum(x => x.Qty * x.UnitCost);
                if (totalAmt <= 0) continue;
                var supCode = QueryTx(c, t, "SELECT code||' — '||name FROM suppliers WHERE id=$id", r => S(r, 0), ("$id", supId)).FirstOrDefault() ?? $"NCC#{supId}";
                var invNo = "NK-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                var note = $"Công nợ Nhà cung cấp theo Tồn kho bổ sung ({supCode} · {lines.Sum(x => x.Qty):N0} SP)";
                Exec(c, t, @"INSERT INTO invoices(invoice_no,invoice_type,supplier_id,issued_at,due_at,amount_vnd,notes)
                    VALUES($no,'PURCHASE',$sup,datetime('now','+7 hours'),date('now','+7 hours','+30 days'),$amt,$note)",
                    ("$no", invNo), ("$sup", supId), ("$amt", totalAmt), ("$note", note));
                var invId = N(c, t, "SELECT last_insert_rowid()");
                foreach (var ln in lines)
                {
                    Exec(c, t, @"INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd)
                        VALUES($i,$d,$p,$q,$c)",
                        ("$i", invId), ("$d", ln.Label), ("$p", ln.ProductId), ("$q", ln.Qty), ("$c", ln.UnitCost));
                }
                purchaseCreated++;
            }

            // 2A. Đối soát đơn hàng lắp đặt / thương mại đã hoàn thành (v7_orders COMPLETED, loại trừ RENEWAL) nhưng chưa có chứng từ SALE / SERVICE
            var completedOrders = QueryTx(c, t, @"
                SELECT o.id, o.code, o.customer_id, o.unit_price_vnd, COALESCE(o.installer_fee_vnd,0), COALESCE(o.installer,''),
                       COALESCE(NULLIF(substr(o.completed_at,1,10),''), NULLIF(substr(o.created_at,1,10),''), date('now')),
                       COALESCE(o.no_install_fee,0)
                FROM v7_orders o
                WHERE o.status='COMPLETED' AND o.deleted_at IS NULL AND COALESCE(o.order_kind,'INSTALL') NOT IN ('RENEWAL','CONSIGNMENT')",
                r => (Id: L(r, 0), Code: S(r, 1), CustId: L(r, 2), TotalPrice: L(r, 3), Fee: L(r, 4), Installer: S(r, 5), IssuedDate: S(r, 6), NoInst: L(r, 7) == 1));

            foreach (var ord in completedOrders)
            {
                if (ord.TotalPrice > 0 && N(c, t, "SELECT COUNT(*) FROM invoices WHERE v7_order_id=$o AND invoice_type='SALE' AND deleted_at IS NULL AND status<>'VOID'", ("$o", ord.Id)) == 0)
                {
                    var invNo = "HD-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                    var ordNote = ord.NoInst ? $"Đơn hàng {ord.Code} (Không tính công lắp — Giá chưa lắp)" : $"Đơn hàng lắp đặt {ord.Code}";
                    var ordDescPrefix = ord.NoInst ? "Thiết bị (Không tính công lắp)" : "Thiết bị & lắp đặt";
                    Exec(c, t, @"INSERT INTO invoices(invoice_no,invoice_type,customer_id,v7_order_id,issued_at,due_at,amount_vnd,notes)
                        VALUES($no,'SALE',$c,$o,$issued,date($issued,'+30 days'),$amt,$note)",
                        ("$no", invNo), ("$c", ord.CustId), ("$o", ord.Id), ("$issued", ord.IssuedDate), ("$amt", ord.TotalPrice), ("$note", ordNote));
                    var invId = N(c, t, "SELECT last_insert_rowid()");
                    var ordLines = QueryTx(c, t, @"
                        SELECT l.product_id, p.name, SUM(l.quantity), l.unit_price_vnd
                        FROM v7_order_lines l JOIN products p ON p.id=l.product_id
                        WHERE l.order_id=$o AND l.deleted_at IS NULL
                        GROUP BY l.product_id, p.name, l.unit_price_vnd",
                        r => (ProdId: L(r, 0), Name: S(r, 1), Qty: L(r, 2), Price: L(r, 3)),
                        ("$o", ord.Id));
                    foreach (var ln in ordLines)
                    {
                        Exec(c, t, @"INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd)
                            VALUES($i,$d,$p,$q,$u)",
                            ("$i", invId), ("$d", $"{ordDescPrefix}: {ln.Name}"), ("$p", ln.ProdId), ("$q", ln.Qty), ("$u", ln.Price));
                    }
                    saleCreated++;
                }

                if (!ord.NoInst && ord.Fee > 0 && N(c, t, "SELECT COUNT(*) FROM invoices WHERE v7_order_id=$o AND invoice_type='SERVICE' AND deleted_at IS NULL AND status<>'VOID'", ("$o", ord.Id)) == 0)
                {
                    var srvNo = "CL-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                    var partnerLabel = !string.IsNullOrWhiteSpace(ord.Installer) ? ord.Installer : "Nhân sự lắp đặt";
                    Exec(c, t, @"INSERT INTO invoices(invoice_no,invoice_type,v7_order_id,issued_at,due_at,amount_vnd,notes)
                        VALUES($no,'SERVICE',$o,$issued,date($issued,'+15 days'),$fee,$note)",
                        ("$no", srvNo), ("$o", ord.Id), ("$issued", ord.IssuedDate), ("$fee", ord.Fee), ("$note", $"{partnerLabel} — Công lắp đặt đơn {ord.Code}"));
                    var srvInvId = N(c, t, "SELECT last_insert_rowid()");
                    Exec(c, t, @"INSERT INTO invoice_lines(invoice_id,description,quantity,unit_price_vnd)
                        VALUES($i,$d,1,$fee)",
                        ("$i", srvInvId), ("$d", $"Công lắp đặt đơn {ord.Code}"), ("$fee", ord.Fee));
                    serviceCreated++;
                }
            }

            // 3. Đối soát lịch sử gia hạn (renewals) chưa có chứng từ RENEWAL
            var missingRenewals = QueryTx(c, t, @"
                SELECT r.id, COALESCE(r.customer_id, a.customer_id), a.product_id, r.amount_vnd, r.payment_method, COALESCE(r.seller_name,''),
                       u.imei, COALESCE(a.plate_no,''),
                       COALESCE(NULLIF(a.device_type_label,''), CASE WHEN p.sku='SP000001' THEN 'XANHGPS' WHEN p.sku='DX00002' THEN 'NASA-4G-21000' WHEN p.sku='DX00003' THEN 'TG2000' ELSE p.name END, p.sku),
                       COALESCE(NULLIF(substr(r.renewed_at,1,10),''), date('now'))
                FROM renewals r
                JOIN activations a ON a.id=r.activation_id
                JOIN stock_units u ON u.id=a.stock_unit_id
                JOIN products p ON p.id=a.product_id
                WHERE r.deleted_at IS NULL AND a.deleted_at IS NULL AND r.amount_vnd > 0
                  AND NOT EXISTS (
                      SELECT 1 FROM invoices i
                      WHERE (i.renewal_id=r.id OR (r.v7_order_id IS NOT NULL AND i.v7_order_id=r.v7_order_id))
                        AND i.invoice_type='RENEWAL' AND i.deleted_at IS NULL AND i.status<>'VOID'
                  )",
                r => (Id: L(r, 0), CustId: L(r, 1), ProdId: L(r, 2), Price: L(r, 3), PayMethod: S(r, 4), SellerName: S(r, 5), Imei: S(r, 6), PlateNo: S(r, 7), DeviceName: S(r, 8), RenewedDate: S(r, 9)));

            foreach (var ren in missingRenewals)
            {
                var invNo = "GH-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                var plateSeg = !string.IsNullOrWhiteSpace(ren.PlateNo) ? $" · Biển số: {ren.PlateNo}" : "";
                var sellerSeg = !string.IsNullOrWhiteSpace(ren.SellerName) ? $" · NV bán hàng: {ren.SellerName}" : "";
                var note = $"Gia hạn 12 tháng · Thiết bị: {ren.DeviceName} (IMEI: {ren.Imei}{plateSeg}){sellerSeg}";
                Exec(c, t, @"INSERT INTO invoices(invoice_no,invoice_type,customer_id,renewal_id,issued_at,due_at,amount_vnd,notes)
                    VALUES($no,'RENEWAL',$c,$r,$issued,date($issued,'+30 days'),$amt,$note)",
                    ("$no", invNo), ("$c", ren.CustId), ("$r", ren.Id), ("$issued", ren.RenewedDate), ("$amt", ren.Price), ("$note", note));
                var invId = N(c, t, "SELECT last_insert_rowid()");
                Exec(c, t, @"INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd)
                    VALUES($i,$d,$p,1,$amt)",
                    ("$i", invId), ("$d", note), ("$p", ren.ProdId), ("$amt", ren.Price));
                if (ren.PayMethod == "CASH")
                    InsertPayment(c, t, invId, ren.Price, "CASH");
                renewalCreated++;
            }

            // 4. Đồng bộ an toàn công nợ gia hạn trả NCC (GNCC-... · PURCHASE) cho các Đơn gia hạn GH7 từ kỳ T11/2026 trở đi (>= 2026-11-01)
            //    Tuyệt đối bỏ qua <= 2026-10-31 để bảo toàn chứng từ chốt đầu kỳ T10 của Kế toán
            var isMainRecon = IsMainDeveloper(c, t, ActorId);
            var (_, renSupCreated) = GroupPriceResolver.SyncHistoricalRenewalSupplierDebt(
                c, t, recalculateSupplierGroupId: null, actorId: ActorId, isMainDev: isMainRecon);
            purchaseCreated += renSupCreated;

            // 5. Đồng bộ an toàn công nợ Phải trả NCC (LNCC-... · PURCHASE) cho các Đơn lắp đặt / Thương mại (SO7 / TM7)
            //    chọn chế độ Hãng / NCC đi lắp & Không trừ tồn kho từ kỳ T11/2026 trở đi (>= 2026-11-01)
            var (_, partnerSupCreated) = GroupPriceResolver.SyncHistoricalPartnerOrderSupplierDebt(
                c, t, recalculateSupplierGroupId: null, actorId: ActorId, isMainDev: isMainRecon);
            purchaseCreated += partnerSupCreated;

            if (purchaseCreated + saleCreated + renewalCreated + serviceCreated > 0)
            {
                Log(c, t, "RECONCILE", "FINANCE", 0, $"Đồng bộ kế toán: +{purchaseCreated} HĐ Nhập/NCC, +{saleCreated} HĐ Khách, +{renewalCreated} HĐ Gia hạn, +{serviceCreated} HĐ Kỹ thuật");
            }
            return (purchaseCreated, saleCreated, renewalCreated, serviceCreated);
        });
    }

    public (int OrdersSynced, int InvoicesCreated) SyncHistoricalRenewalSupplierDebt(long? recalculateSupplierGroupId = null, long actorId = 0)
    {
        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        if (effActor > 0) ActorId = effActor;
        using var scope = effActor > 0 ? AuditRuntime.As(effActor) : null;
        try
        {
            return Tx((c, t) =>
            {
                var isMain = IsMainDeveloper(c, t, effActor);
                var ren = GroupPriceResolver.SyncHistoricalRenewalSupplierDebt(c, t, recalculateSupplierGroupId, effActor, isMain);
                var part = GroupPriceResolver.SyncHistoricalPartnerOrderSupplierDebt(c, t, recalculateSupplierGroupId, effActor, isMain);
                return (ren.OrdersSynced + part.OrdersSynced, ren.InvoicesCreated + part.InvoicesCreated);
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public List<CompletedOrderSnapshotVm> CompletedOrderSnapshots()
    {
        using var c = Open();
        var orderLinesMap = new Dictionary<long, List<OrderSnapshotLineVm>>();
        var rawOrderLines = Query(c, @"
            SELECT l.order_id, COALESCE(p.sku,''), COALESCE(p.name,''), l.quantity, l.unit_price_vnd,
                   COALESCE(l.imei,''), COALESCE(l.plate_no,''), COALESCE(l.vin_no,'')
            FROM v7_order_lines l
            JOIN products p ON p.id=l.product_id
            JOIN v7_orders o ON o.id=l.order_id
            WHERE l.deleted_at IS NULL AND o.deleted_at IS NULL AND o.status<>'CANCELLED'
            ORDER BY l.order_id, l.id",
            r => (OrderId: L(r, 0), Sku: S(r, 1), Name: S(r, 2), Qty: L(r, 3), Price: L(r, 4), Imei: S(r, 5), Plate: S(r, 6), Vin: S(r, 7)));

        foreach (var rl in rawOrderLines)
        {
            if (!orderLinesMap.TryGetValue(rl.OrderId, out var list))
            {
                list = [];
                orderLinesMap[rl.OrderId] = list;
            }
            var notes = new List<string>();
            if (!string.IsNullOrWhiteSpace(rl.Imei)) notes.Add($"IMEI: {rl.Imei}");
            if (!string.IsNullOrWhiteSpace(rl.Plate)) notes.Add($"BS: {rl.Plate}");
            if (!string.IsNullOrWhiteSpace(rl.Vin) && !string.Equals(rl.Vin, rl.Imei, StringComparison.OrdinalIgnoreCase)) notes.Add(rl.Vin);
            list.Add(new OrderSnapshotLineVm(rl.Sku, "", rl.Name, string.Join(" · ", notes), rl.Qty, rl.Price));
        }

        var orders = Query(c, @"
            SELECT o.id, o.code,
                   CASE
                     WHEN o.completed_at IS NOT NULL AND COALESCE(trim(o.activated_at),'')<>''
                       THEN trim(o.activated_at) || substr(datetime(o.completed_at,'+7 hours'),11,9)
                     WHEN o.completed_at IS NOT NULL
                       THEN datetime(o.completed_at,'+7 hours')
                     WHEN o.created_at IS NOT NULL
                       THEN datetime(o.created_at,'+7 hours')
                     ELSE ''
                   END AS resolved_completed_at,
                   COALESCE(o.activated_at, ''),
                   COALESCE(cu.code, ''),
                   CASE WHEN COALESCE(cu.representative_name,'')<>'' THEN cu.name || ' (ĐD: ' || cu.representative_name || ')' ELSE cu.name END,
                   COALESCE(o.contact_name, ''),
                   COALESCE(o.seller_record_id, cu.seller_id),
                   COALESCE(sl.code||' — '||sl.full_name, NULLIF(o.sale_source,''), NULLIF(cu.source_name,''), 'Chưa gán NV bán hàng'),
                   COALESCE(
                     (SELECT group_concat(p2.sku || ' — ' || p2.name || ' (x' || l2.quantity || COALESCE(CASE WHEN l2.imei IS NOT NULL AND l2.imei<>'' THEN ' · IMEI: ' || l2.imei ELSE '' END, '') || ')', '; ')
                      FROM v7_order_lines l2 JOIN products p2 ON p2.id=l2.product_id WHERE l2.order_id=o.id AND l2.deleted_at IS NULL),
                     p.sku || ' — ' || p.name
                   ),
                   o.quantity,
                   o.unit_price_vnd,
                   COALESCE(
                     NULLIF((SELECT SUM(l3.unit_cost_snapshot_vnd * l3.quantity) FROM v7_order_lines l3 WHERE l3.order_id=o.id AND l3.deleted_at IS NULL), 0),
                     o.unit_cost_snapshot_vnd,
                     0
                   ),
                   COALESCE(o.installer_fee_vnd, 0),
                   CASE
                     WHEN COALESCE(o.order_kind,'INSTALL')='RENEWAL' THEN 'Đơn gia hạn dịch vụ'
                     WHEN COALESCE(o.order_kind,'INSTALL')='COMMERCIAL' THEN 'Đơn thương mại (Không lắp)'
                     WHEN o.source='PARTNER' THEN '[Hãng] ' || COALESCE(NULLIF(o.installer,''),'Hãng lắp')
                     ELSE COALESCE(NULLIF(o.installer,''),'ĐV lắp nội bộ')
                   END,
                   COALESCE(o.deduct_stock, 1),
                   COALESCE((SELECT i.invoice_no FROM invoices i WHERE i.v7_order_id=o.id AND i.invoice_type IN ('SALE','RENEWAL') AND i.deleted_at IS NULL ORDER BY i.id DESC LIMIT 1), '—'),
                   COALESCE((SELECT i.status FROM invoices i WHERE i.v7_order_id=o.id AND i.invoice_type IN ('SALE','RENEWAL') AND i.deleted_at IS NULL ORDER BY i.id DESC LIMIT 1), 'OPEN'),
                   o.status,
                   COALESCE(p.sku,''),
                   COALESCE(p.name,''),
                   COALESCE(o.notes,'')
            FROM v7_orders o
            JOIN customers cu ON cu.id = o.customer_id
            JOIN products p ON p.id = o.product_id
            LEFT JOIN v7_sellers sl ON sl.id = COALESCE(o.seller_record_id, cu.seller_id)
            WHERE o.status <> 'CANCELLED' AND COALESCE(o.order_kind,'INSTALL') <> 'CONSIGNMENT' AND o.deleted_at IS NULL
            ORDER BY CASE WHEN o.status='COMPLETED' THEN 0 ELSE 1 END, resolved_completed_at DESC, o.id DESC",
            r =>
            {
                var ordId = L(r, 0);
                var qty = L(r, 10);
                var totalRev = L(r, 11);
                var lines = orderLinesMap.TryGetValue(ordId, out var mapped) && mapped.Count > 0
                    ? mapped
                    : [new OrderSnapshotLineVm(S(r, 19), "", S(r, 20), "", qty > 0 ? qty : 1, qty > 0 ? totalRev / qty : totalRev)];
                return new CompletedOrderSnapshotVm(
                    ordId, S(r, 1), S(r, 2), S(r, 3), S(r, 4), S(r, 5), S(r, 6),
                    r.IsDBNull(7) ? null : L(r, 7),
                    S(r, 8), S(r, 9), qty, totalRev, L(r, 12), L(r, 13), S(r, 14), L(r, 15) == 1, S(r, 16), S(r, 17), S(r, 18), lines, S(r, 21));
            });

        var batchLinesMap = new Dictionary<long, List<OrderSnapshotLineVm>>();
        var rawBatchLines = Query(c, @"
            SELECT il.invoice_id, COALESCE(p.sku,''), il.description, il.quantity, il.unit_price_vnd
            FROM invoice_lines il
            JOIN invoices i ON i.id=il.invoice_id
            LEFT JOIN products p ON p.id=il.product_id
            WHERE il.deleted_at IS NULL AND i.deleted_at IS NULL
              AND i.invoice_type='SALE' AND i.v7_order_id IS NULL AND i.status<>'VOID'
            ORDER BY il.invoice_id, il.id",
            r => (InvId: L(r, 0), Sku: S(r, 1), Desc: S(r, 2), Qty: L(r, 3), Price: L(r, 4)));

        foreach (var bl in rawBatchLines)
        {
            if (!batchLinesMap.TryGetValue(bl.InvId, out var list))
            {
                list = [];
                batchLinesMap[bl.InvId] = list;
            }
            list.Add(OrderSnapshotLineVm.FromDescription(bl.Sku, bl.Desc, bl.Qty, bl.Price));
        }

        // Bổ sung các chứng từ SALE thiết bị đang hoạt động của Khách hàng/HTX (không qua v7_orders) để Kế toán thống kê đầy đủ Snapshot
        var actBatches = Query(c, @"
            SELECT i.id, i.invoice_no,
                   CASE
                     WHEN length(trim(COALESCE(i.issued_at,''))) > 10 THEN replace(substr(trim(i.issued_at),1,19),'T',' ')
                     WHEN i.created_at IS NOT NULL AND substr(datetime(replace(substr(i.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(i.issued_at)
                       THEN datetime(replace(substr(i.created_at,1,19),'T',' '),'+7 hours')
                     WHEN i.invoice_no LIKE 'HD-KH%'
                       THEN trim(i.issued_at) || ' 23:59:59'
                     ELSE trim(COALESCE(i.issued_at,'')) || ' 00:00:00'
                   END AS resolved_issued_at,
                   COALESCE(substr(trim(i.issued_at),1,10), ''),
                   COALESCE(cu.code, ''),
                   CASE WHEN COALESCE(cu.representative_name,'')<>'' THEN cu.name || ' (ĐD: ' || cu.representative_name || ')' ELSE cu.name END,
                   '',
                   cu.seller_id,
                   COALESCE(sl.code||' — '||sl.full_name, NULLIF(cu.source_name,''), 'Chưa gán NV bán hàng'),
                   COALESCE(
                     (SELECT group_concat(COALESCE(p2.sku||' — ','') || il.description || ' (x' || il.quantity || ' · ' || il.unit_price_vnd || ' ₫)', '; ')
                      FROM invoice_lines il LEFT JOIN products p2 ON p2.id=il.product_id WHERE il.invoice_id=i.id AND il.deleted_at IS NULL),
                     i.notes
                   ),
                   COALESCE((SELECT SUM(il2.quantity) FROM invoice_lines il2 WHERE il2.invoice_id=i.id AND il2.deleted_at IS NULL), 1),
                   i.amount_vnd,
                   COALESCE((SELECT SUM(CASE WHEN il3.unit_price_vnd > 0 THEN il3.quantity * COALESCE(p3.base_cost_vnd, 0) ELSE 0 END) FROM invoice_lines il3 LEFT JOIN products p3 ON p3.id=il3.product_id WHERE il3.invoice_id=i.id AND il3.deleted_at IS NULL), 0),
                   0,
                   CASE WHEN i.invoice_no LIKE 'HD-KH%' THEN 'Bảng kê công nợ kỳ trước' ELSE 'Chứng từ bán hàng' END,
                   1,
                   i.invoice_no,
                   i.status,
                   COALESCE(i.notes,'')
            FROM invoices i
            JOIN customers cu ON cu.id = i.customer_id
            LEFT JOIN v7_sellers sl ON sl.id = cu.seller_id
            WHERE i.invoice_type = 'SALE' AND i.v7_order_id IS NULL AND i.status <> 'VOID' AND i.deleted_at IS NULL
            ORDER BY resolved_issued_at DESC, i.id DESC",
            r =>
            {
                var invId = L(r, 0);
                var qty = L(r, 10);
                var amt = L(r, 11);
                var lines = batchLinesMap.TryGetValue(invId, out var mapped) && mapped.Count > 0
                    ? mapped
                    : [OrderSnapshotLineVm.FromDescription("", S(r, 18), qty > 0 ? qty : 1, amt)];
                return new CompletedOrderSnapshotVm(
                    -invId, S(r, 1), S(r, 2), S(r, 3), S(r, 4), S(r, 5), S(r, 6),
                    r.IsDBNull(7) ? null : L(r, 7),
                    S(r, 8), S(r, 9), qty, amt, L(r, 12), L(r, 13), S(r, 14), L(r, 15) == 1, S(r, 16), S(r, 17), "ACTIVATION_BATCH", lines, S(r, 18));
            });

        orders.AddRange(actBatches);
        return orders;
    }

    public List<SellerPeriodStatVm> SellerPeriodStats(DateTime? from = null, DateTime? to = null)
    {
        using var c = Open();
        string? fromSql = from?.ToString(VnDateTimeHelper.SqlFormat, CultureInfo.InvariantCulture);
        string? toSql = to?.ToString(VnDateTimeHelper.SqlFormat, CultureInfo.InvariantCulture);

        const string ordTs = "CASE WHEN o.completed_at IS NOT NULL AND COALESCE(trim(o.activated_at),'')<>'' THEN trim(o.activated_at)||substr(datetime(o.completed_at,'+7 hours'),11,9) WHEN o.completed_at IS NOT NULL THEN datetime(o.completed_at,'+7 hours') ELSE datetime(o.created_at,'+7 hours') END";
        const string invTs = "CASE WHEN length(trim(COALESCE(i.issued_at,'')))>10 THEN replace(substr(trim(i.issued_at),1,19),'T',' ') WHEN i.created_at IS NOT NULL AND substr(datetime(replace(substr(i.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(i.issued_at) THEN datetime(replace(substr(i.created_at,1,19),'T',' '),'+7 hours') ELSE trim(COALESCE(i.issued_at,''))||' 00:00:00' END";
        const string renTs = "CASE WHEN length(trim(COALESCE(r.renewed_at,'')))>10 THEN replace(substr(trim(r.renewed_at),1,19),'T',' ') WHEN r.created_at IS NOT NULL AND substr(datetime(replace(substr(r.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(r.renewed_at) THEN datetime(replace(substr(r.created_at,1,19),'T',' '),'+7 hours') ELSE trim(COALESCE(r.renewed_at,''))||' 00:00:00' END";

        var ordRangeCond = $"AND COALESCE(o.order_kind,'INSTALL') NOT IN ('RENEWAL','CONSIGNMENT') AND COALESCE(o.unit_price_vnd,0)>0 AND ($from IS NULL OR ({ordTs}) >= $from) AND ($to IS NULL OR ({ordTs}) <= $to)";
        var invRangeCond = $"AND ($from IS NULL OR ({invTs}) >= $from) AND ($to IS NULL OR ({invTs}) <= $to)";
        var renRangeCond = $"AND ($from IS NULL OR ({renTs}) >= $from) AND ($to IS NULL OR ({renTs}) <= $to)";

        return Query(c, $@"
            SELECT s.id, s.code, s.full_name, COALESCE(s.phone,''), COALESCE(s.department,'Kinh doanh / Sale'),
                   COALESCE(s.order_commission_vnd,0), COALESCE(s.renewal_commission_vnd,0),
                   (SELECT COUNT(*) FROM v7_orders o LEFT JOIN customers cu ON cu.id=o.customer_id
                    WHERE o.deleted_at IS NULL AND o.status='COMPLETED' {ordRangeCond}
                      AND (COALESCE(o.seller_record_id, cu.seller_id)=s.id OR (o.seller_record_id IS NULL AND (o.sale_source LIKE '%'||s.code||'%' OR o.sale_source LIKE '%'||s.full_name||'%'))))
                   + (SELECT COUNT(*) FROM invoices i JOIN customers cu ON cu.id=i.customer_id
                      WHERE i.deleted_at IS NULL AND i.invoice_type='SALE' AND i.v7_order_id IS NULL AND i.invoice_no NOT LIKE 'HD-KH%' AND i.status<>'VOID' AND cu.seller_id=s.id {invRangeCond}),
                   (SELECT COALESCE(SUM(o.quantity),0) FROM v7_orders o LEFT JOIN customers cu ON cu.id=o.customer_id
                    WHERE o.deleted_at IS NULL AND o.status='COMPLETED' {ordRangeCond}
                      AND (COALESCE(o.seller_record_id, cu.seller_id)=s.id OR (o.seller_record_id IS NULL AND (o.sale_source LIKE '%'||s.code||'%' OR o.sale_source LIKE '%'||s.full_name||'%'))))
                   + (SELECT COALESCE(SUM(il.quantity),0) FROM invoices i JOIN invoice_lines il ON il.invoice_id=i.id JOIN products p ON p.id=il.product_id JOIN customers cu ON cu.id=i.customer_id
                      WHERE i.deleted_at IS NULL AND il.deleted_at IS NULL AND i.invoice_type='SALE' AND i.v7_order_id IS NULL AND i.invoice_no NOT LIKE 'HD-KH%' AND p.is_serialized=1 AND i.status<>'VOID' AND cu.seller_id=s.id {invRangeCond}),
                   (SELECT COALESCE(SUM(o.unit_price_vnd),0) FROM v7_orders o LEFT JOIN customers cu ON cu.id=o.customer_id
                    WHERE o.deleted_at IS NULL AND o.status='COMPLETED' {ordRangeCond}
                      AND (COALESCE(o.seller_record_id, cu.seller_id)=s.id OR (o.seller_record_id IS NULL AND (o.sale_source LIKE '%'||s.code||'%' OR o.sale_source LIKE '%'||s.full_name||'%'))))
                   + (SELECT COALESCE(SUM(i.amount_vnd),0) FROM invoices i JOIN customers cu ON cu.id=i.customer_id
                      WHERE i.deleted_at IS NULL AND i.invoice_type='SALE' AND i.v7_order_id IS NULL AND i.invoice_no NOT LIKE 'HD-KH%' AND i.status<>'VOID' AND cu.seller_id=s.id {invRangeCond}),
                   (SELECT COALESCE(SUM(o.unit_cost_snapshot_vnd),0) FROM v7_orders o LEFT JOIN customers cu ON cu.id=o.customer_id
                    WHERE o.deleted_at IS NULL AND o.status='COMPLETED' {ordRangeCond}
                      AND (COALESCE(o.seller_record_id, cu.seller_id)=s.id OR (o.seller_record_id IS NULL AND (o.sale_source LIKE '%'||s.code||'%' OR o.sale_source LIKE '%'||s.full_name||'%'))))
                   + (SELECT COALESCE(SUM(il.quantity * COALESCE(p.base_cost_vnd,0)),0) FROM invoices i JOIN invoice_lines il ON il.invoice_id=i.id LEFT JOIN products p ON p.id=il.product_id JOIN customers cu ON cu.id=i.customer_id
                      WHERE i.deleted_at IS NULL AND il.deleted_at IS NULL AND i.invoice_type='SALE' AND i.v7_order_id IS NULL AND i.invoice_no NOT LIKE 'HD-KH%' AND i.status<>'VOID' AND cu.seller_id=s.id {invRangeCond}),
                   (SELECT COALESCE(SUM(COALESCE(o.installer_fee_vnd,0)),0) FROM v7_orders o LEFT JOIN customers cu ON cu.id=o.customer_id
                    WHERE o.deleted_at IS NULL AND o.status='COMPLETED' {ordRangeCond}
                      AND (COALESCE(o.seller_record_id, cu.seller_id)=s.id OR (o.seller_record_id IS NULL AND (o.sale_source LIKE '%'||s.code||'%' OR o.sale_source LIKE '%'||s.full_name||'%')))),
                   (SELECT COUNT(*) FROM renewals r JOIN activations a ON a.id=r.activation_id
                    WHERE r.deleted_at IS NULL AND a.deleted_at IS NULL {renRangeCond}
                      AND (r.seller_id=s.id OR (r.seller_id IS NULL AND (r.seller_name LIKE '%'||s.code||'%' OR r.seller_name LIKE '%'||s.full_name||'%')))),
                   (SELECT COALESCE(SUM(r.amount_vnd),0) FROM renewals r JOIN activations a ON a.id=r.activation_id
                    WHERE r.deleted_at IS NULL AND a.deleted_at IS NULL {renRangeCond}
                      AND (r.seller_id=s.id OR (r.seller_id IS NULL AND (r.seller_name LIKE '%'||s.code||'%' OR r.seller_name LIKE '%'||s.full_name||'%')))),
                   (SELECT COALESCE(SUM(i.amount_vnd),0) FROM invoices i
                    WHERE i.deleted_at IS NULL AND i.invoice_type='COMMISSION' AND i.status<>'VOID' {invRangeCond}
                      AND (i.notes LIKE '%'||s.code||'%' OR i.notes LIKE '%'||s.full_name||'%')),
                   COALESCE(s.notes,'')
            FROM v7_sellers s
            WHERE s.deleted_at IS NULL
            ORDER BY s.id ASC",
            r => new SellerPeriodStatVm(
                L(r,0), S(r,1), S(r,2), S(r,3), S(r,4), L(r,5), L(r,6),
                L(r,7), L(r,8), L(r,9), L(r,10), L(r,11), L(r,12), L(r,13), L(r,14), S(r,15)),
            ("$from", fromSql), ("$to", toSql));
    }

    public bool IsMainDeveloperActor(long actorId)
    {
        if (actorId <= 0) return false;
        using var c = Open();
        return IsMainDeveloper(c, null, actorId);
    }

    public List<(long Id, string Code, string Label)> OrderRefChoices()
    {
        using var c = Open();
        return Query(c, @"
            SELECT o.id, o.code, o.code || ' — ' || cu.name || ' (' || o.quantity || ' SP · ' || COALESCE(o.installer, 'Chưa ĐP') || ')'
            FROM v7_orders o
            JOIN customers cu ON cu.id=o.customer_id
            WHERE o.deleted_at IS NULL AND o.status<>'CANCELLED'
            ORDER BY o.id DESC LIMIT 200",
            r => (L(r, 0), S(r, 1), S(r, 2)));
    }

    public List<ExpenseCategoryVm> ExpenseCategories(bool includeInactive = false, string? direction = null)
    {
        using var c = Open();
        var activeCond = includeInactive ? "" : "AND ec.is_active=1";
        var dirCond = direction is "IN" or "OUT" ? "AND COALESCE(ec.direction,'OUT')=$dir" : "";
        return Query(c, $@"
            SELECT ec.id, ec.code, ec.name,
                   COALESCE(ec.group_name, CASE WHEN COALESCE(ec.direction,'OUT')='IN' THEN '4. Thu tài chính & Khác' ELSE '5. Chi phí Khác' END),
                   COALESCE(ec.target_entity,'FREE'), COALESCE(ec.default_note,''),
                   COALESCE(ec.sort_order,100), COALESCE(ec.is_system,0), COALESCE(ec.is_active,1),
                   (SELECT COUNT(*) FROM payments p WHERE p.deleted_at IS NULL AND p.expense_category_id=ec.id),
                   (SELECT COALESCE(SUM(p.amount_vnd),0) FROM payments p WHERE p.deleted_at IS NULL AND p.expense_category_id=ec.id),
                   COALESCE(ec.direction, 'OUT')
            FROM expense_categories ec
            WHERE ec.deleted_at IS NULL {activeCond} {dirCond}
            ORDER BY CASE WHEN COALESCE(ec.direction,'OUT')='IN' THEN 0 ELSE 1 END, ec.sort_order ASC, ec.id ASC",
            r => new ExpenseCategoryVm(
                L(r, 0), S(r, 1), S(r, 2), S(r, 3), S(r, 4), S(r, 5),
                (int)L(r, 6), L(r, 7) == 1, L(r, 8) == 1, L(r, 9), L(r, 10), S(r, 11)),
            ("$dir", direction ?? ""));
    }

    private static string SlugCashCategoryCode(string direction, string rawName)
    {
        var prefix = direction == "IN" ? "THU_" : "CHI_";
        var norm = (rawName ?? "").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(prefix);
        bool lastUnderscore = true;
        foreach (var ch in norm)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            var mapped = ch switch { 'đ' or 'Đ' => 'D', _ => char.ToUpperInvariant(ch) };
            if (char.IsLetterOrDigit(mapped) && mapped <= 127)
            {
                sb.Append(mapped);
                lastUnderscore = false;
            }
            else if (!lastUnderscore && sb.Length > 4)
            {
                sb.Append('_');
                lastUnderscore = true;
            }
            if (sb.Length >= 22) break;
        }
        var res = sb.ToString().TrimEnd('_');
        return res.Length <= 4 ? prefix + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant() : res;
    }

    public long SaveExpenseCategory(long? id, string? code, string name, string groupName, string targetEntity, string defaultNote, int sortOrder, bool isActive, string direction = "OUT")
    {
        var cleanDir = direction == "IN" ? "IN" : "OUT";
        var dirLabel = cleanDir == "IN" ? "khoản thu" : "khoản chi";
        var cleanName = (name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanName))
            throw new InvalidOperationException($"Vui lòng nhập Tên {dirLabel}.");
        var defaultGrp = cleanDir == "IN" ? "4. Thu tài chính & Khác" : "5. Chi phí Khác";
        var cleanGroup = string.IsNullOrWhiteSpace(groupName) ? defaultGrp : groupName.Trim();
        var cleanTarget = targetEntity is "SUPPLIER" or "INSTALLER" or "SELLER" or "CUSTOMER" ? targetEntity : "FREE";
        var cleanNote = (defaultNote ?? "").Trim();
        var effSort = sortOrder > 0 ? sortOrder : 100;

        return Tx((c, t) =>
        {
            if (id is > 0)
            {
                var existing = QueryTx(c, t, "SELECT id, code, COALESCE(direction,'OUT'), is_system FROM expense_categories WHERE id=$id AND deleted_at IS NULL",
                    r => (Id: L(r, 0), Code: S(r, 1), Dir: S(r, 2), Sys: L(r, 3) == 1), ("$id", id.Value)).SingleOrDefault();
                if (existing.Id == 0) throw new InvalidOperationException("Không tìm thấy khoản thu/chi.");

                var nextDir = existing.Sys ? existing.Dir : cleanDir;
                var nextCode = existing.Sys || string.IsNullOrWhiteSpace(code)
                    ? existing.Code
                    : code.Trim().ToUpperInvariant().Replace(' ', '_');
                if (!string.Equals(nextCode, existing.Code, StringComparison.OrdinalIgnoreCase) &&
                    N(c, t, "SELECT COUNT(*) FROM expense_categories WHERE UPPER(code)=UPPER($c) AND id<>$id", ("$c", nextCode), ("$id", existing.Id)) > 0)
                {
                    throw new InvalidOperationException($"Mã khoản '{nextCode}' đã tồn tại.");
                }

                Exec(c, t, @"UPDATE expense_categories
                    SET code=$c, direction=$dir, name=$n, group_name=$g, target_entity=$t, default_note=$note, sort_order=$sort, is_active=$act
                    WHERE id=$id",
                    ("$c", nextCode), ("$dir", nextDir), ("$n", cleanName), ("$g", cleanGroup), ("$t", cleanTarget),
                    ("$note", cleanNote), ("$sort", effSort), ("$act", isActive ? 1 : 0), ("$id", existing.Id));
                Log(c, t, "SAVE_EXPENSE_CATEGORY", "EXPENSE_CATEGORY", existing.Id, $"Cập nhật {(nextDir == "IN" ? "khoản thu" : "khoản chi")} {nextCode} — {cleanName}");
                return existing.Id;
            }
            else
            {
                var newCode = string.IsNullOrWhiteSpace(code) ? SlugCashCategoryCode(cleanDir, cleanName) : code.Trim().ToUpperInvariant().Replace(' ', '_');
                var baseCode = newCode;
                int suffix = 2;
                while (N(c, t, "SELECT COUNT(*) FROM expense_categories WHERE UPPER(code)=UPPER($c)", ("$c", newCode)) > 0)
                {
                    newCode = $"{baseCode}_{suffix++}";
                }

                Exec(c, t, @"INSERT INTO expense_categories(code,direction,name,group_name,target_entity,default_note,sort_order,is_system,is_active)
                    VALUES($c,$dir,$n,$g,$t,$note,$sort,0,$act)",
                    ("$c", newCode), ("$dir", cleanDir), ("$n", cleanName), ("$g", cleanGroup), ("$t", cleanTarget),
                    ("$note", cleanNote), ("$sort", effSort), ("$act", isActive ? 1 : 0));
                var newId = N(c, t, "SELECT last_insert_rowid()");
                Log(c, t, "SAVE_EXPENSE_CATEGORY", "EXPENSE_CATEGORY", newId, $"Tạo mới {dirLabel} {newCode} — {cleanName}");
                return newId;
            }
        });
    }

    public string DeleteExpenseCategory(long id)
    {
        return Tx((c, t) =>
        {
            var cur = QueryTx(c, t, "SELECT id, code, name, is_system, COALESCE(direction,'OUT') FROM expense_categories WHERE id=$id AND deleted_at IS NULL",
                r => (Id: L(r, 0), Code: S(r, 1), Name: S(r, 2), Sys: L(r, 3) == 1, Dir: S(r, 4)), ("$id", id)).SingleOrDefault();
            if (cur.Id == 0) throw new InvalidOperationException("Không tìm thấy khoản thu/chi.");
            var dirLabel = cur.Dir == "IN" ? "khoản thu" : "khoản chi";

            var usedCount = N(c, t, "SELECT COUNT(*) FROM payments WHERE expense_category_id=$id AND deleted_at IS NULL", ("$id", id));
            if (usedCount > 0 || cur.Sys)
            {
                Exec(c, t, "UPDATE expense_categories SET is_active=0 WHERE id=$id", ("$id", id));
                Log(c, t, "SAVE_EXPENSE_CATEGORY", "EXPENSE_CATEGORY", id, $"Ngừng sử dụng {dirLabel} {cur.Code} — {cur.Name} (đã map {usedCount} phiếu)");
                return usedCount > 0
                    ? $"Khoản '{cur.Name}' đang map với {usedCount} phiếu Thu/Chi bên Sổ quỹ nên đã chuyển sang Ngừng sử dụng (ẩn khi lập phiếu mới, giữ nguyên lịch sử đã map)."
                    : $"Đã ẩn {dirLabel} mặc định '{cur.Name}' khỏi danh sách chọn khi lập phiếu (có thể bấm Sửa để bật lại bất kỳ lúc nào).";
            }

            if (IsMainDeveloper(c, t))
                Exec(c, t, "DELETE FROM expense_categories WHERE id=$id", ("$id", id));
            else
                Exec(c, t, "UPDATE expense_categories SET deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now'), is_active=0 WHERE id=$id", ("$id", id));

            Log(c, t, "SAVE_EXPENSE_CATEGORY", "EXPENSE_CATEGORY", id, $"Xóa {dirLabel} {cur.Code} — {cur.Name}");
            return $"Đã xóa {dirLabel} '{cur.Name}'.";
        });
    }

    public List<ExpenseVoucherVm> ExpenseVouchers(string? direction = null)
    {
        using var c = Open();
        var dirCond = direction is "IN" or "OUT" ? "AND p.direction=$dir" : "";
        return Query(c, $@"
            SELECT p.id,
                   p.payment_no,
                   CASE
                     WHEN length(trim(COALESCE(p.paid_at,''))) > 10 THEN replace(substr(trim(p.paid_at),1,19),'T',' ')
                     WHEN p.created_at IS NOT NULL AND substr(datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(p.paid_at)
                       THEN datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours')
                     ELSE trim(COALESCE(p.paid_at,'')) || ' 00:00:00'
                   END AS resolved_paid_at,
                   p.method,
                   p.amount_vnd,
                   ec.id,
                   COALESCE(ec.code, CASE WHEN p.direction='IN' THEN 'THU_KHAC' ELSE 'CHI_KHAC' END),
                   COALESCE(ec.name, CASE WHEN p.direction='IN' THEN 'Khoản thu khác' ELSE 'Khoản chi khác' END),
                   COALESCE(ec.group_name, CASE WHEN p.direction='IN' THEN '4. Thu tài chính & Khác' ELSE '5. Chi phí Khác' END),
                   CASE
                     WHEN COALESCE(p.payee_name,'')<>'' THEN p.payee_name
                     WHEN pc.id IS NOT NULL THEN pc.name
                     WHEN ic.id IS NOT NULL THEN ic.name
                     WHEN ps.id IS NOT NULL THEN ps.name
                     WHEN s.id IS NOT NULL THEN s.name
                     WHEN pe.id IS NOT NULL THEN pe.full_name
                     WHEN psl.id IS NOT NULL THEN psl.code || ' — ' || psl.full_name
                     WHEN COALESCE(o.installer,'')<>'' AND p.direction='OUT' THEN o.installer
                     WHEN COALESCE(i.notes,'')<>'' THEN CASE WHEN INSTR(i.notes,' — ')>0 THEN SUBSTR(i.notes,1,INSTR(i.notes,' — ')-1) ELSE i.notes END
                     ELSE '—'
                   END AS resolved_payee,
                   CASE
                     WHEN COALESCE(p.customer_id, i.customer_id) IS NOT NULL THEN 'KH/HTX: ' || COALESCE(pc.name, ic.name, '')
                     WHEN COALESCE(p.supplier_id, i.supplier_id) IS NOT NULL THEN 'NCC: ' || COALESCE(ps.name, s.name, '')
                     WHEN p.employee_id IS NOT NULL THEN 'Kỹ thuật/NS: ' || COALESCE(pe.full_name, '')
                     WHEN p.seller_id IS NOT NULL THEN 'NV bán hàng: ' || COALESCE(psl.code || ' — ' || psl.full_name, '')
                     WHEN COALESCE(p.v7_order_id, i.v7_order_id) IS NOT NULL THEN 'Đơn hàng: ' || COALESCE(o.code, '')
                     ELSE CASE WHEN p.direction='IN' THEN 'Thu trực tiếp' ELSE 'Chi trực tiếp' END
                   END AS linked_entity_label,
                   COALESCE(p.supplier_id, i.supplier_id),
                   COALESCE(p.customer_id, i.customer_id),
                   p.seller_id,
                   COALESCE(p.employee_id, CASE WHEN p.direction='OUT' THEN o.installer_employee_id ELSE NULL END),
                   COALESCE(p.v7_order_id, i.v7_order_id),
                   COALESCE(o.code, ''),
                   i.id,
                   COALESCE(i.invoice_no, ''),
                   COALESCE(i.invoice_type, ''),
                   COALESCE(NULLIF(p.reference_doc,''), COALESCE(i.invoice_no,'')),
                   COALESCE(NULLIF(p.notes,''), COALESCE(i.notes,'')),
                   CASE WHEN COALESCE(p.is_locked,0)=1 OR COALESCE(i.is_locked,0)=1 THEN 1 ELSE 0 END,
                   CASE
                     WHEN u.id IS NULL OR LOWER(COALESCE(u.username,''))='vanlt_it' THEN 'Hệ thống / Kế toán'
                     ELSE COALESCE(u.display_name, u.username)
                   END,
                   p.direction
            FROM payments p
            LEFT JOIN expense_categories ec ON ec.id=p.expense_category_id
            LEFT JOIN payment_allocations pa ON pa.payment_id=p.id AND pa.deleted_at IS NULL
            LEFT JOIN invoices i ON i.id=pa.invoice_id AND i.deleted_at IS NULL
            LEFT JOIN suppliers ps ON ps.id=p.supplier_id
            LEFT JOIN suppliers s ON s.id=i.supplier_id
            LEFT JOIN customers pc ON pc.id=p.customer_id
            LEFT JOIN customers ic ON ic.id=i.customer_id
            LEFT JOIN v7_sellers psl ON psl.id=p.seller_id
            LEFT JOIN employees pe ON pe.id=p.employee_id
            LEFT JOIN v7_orders o ON o.id=COALESCE(p.v7_order_id, i.v7_order_id)
            LEFT JOIN app_users u ON u.id=p.created_by
            WHERE p.deleted_at IS NULL {dirCond}
            ORDER BY resolved_paid_at DESC, p.id DESC",
            r => new ExpenseVoucherVm(
                L(r, 0), S(r, 1), S(r, 2), S(r, 3), L(r, 4),
                r.IsDBNull(5) ? null : L(r, 5), S(r, 6), S(r, 7), S(r, 8),
                S(r, 9), S(r, 10),
                r.IsDBNull(11) ? null : L(r, 11),
                r.IsDBNull(12) ? null : L(r, 12),
                r.IsDBNull(13) ? null : L(r, 13),
                r.IsDBNull(14) ? null : L(r, 14),
                r.IsDBNull(15) ? null : L(r, 15),
                S(r, 16),
                r.IsDBNull(17) ? null : L(r, 17),
                S(r, 18), S(r, 19), S(r, 20), S(r, 21),
                L(r, 22) == 1, S(r, 23), S(r, 24)),
            ("$dir", direction ?? ""));
    }

    private static void RecalculateInvoiceSettlementStatus(SqliteConnection c, SqliteTransaction t, long invId)
    {
        var info = QueryTx(c, t, @"
            SELECT i.amount_vnd, COALESCE(i.offset_vnd,0), i.status,
                   COALESCE((SELECT SUM(allocated_vnd) FROM payment_allocations WHERE invoice_id=i.id AND deleted_at IS NULL), 0)
            FROM invoices i WHERE i.id=$id AND i.deleted_at IS NULL",
            r => (Total: L(r, 0), Offset: L(r, 1), Status: S(r, 2), Paid: L(r, 3)), ("$id", invId)).SingleOrDefault();
        if (string.IsNullOrEmpty(info.Status) || info.Status == "VOID") return;
        var settled = info.Paid + info.Offset;
        var nextStatus = info.Total <= 0 ? "PAID" : (settled <= 0 ? "OPEN" : (settled >= info.Total ? "PAID" : "PARTIAL"));
        Exec(c, t, "UPDATE invoices SET status=$st WHERE id=$id", ("$st", nextStatus), ("$id", invId));
    }

    public long SaveExpenseVoucher(
        long? id,
        long categoryId,
        string method,
        long amountVnd,
        string? paidAt,
        string payeeName,
        long? supplierId,
        long? customerId,
        long? sellerId,
        long? employeeId,
        long? orderId,
        long? invoiceId,
        string referenceDoc,
        string notes,
        string? expectedDirection = null)
    {
        if (categoryId <= 0)
            throw new InvalidOperationException("Vui lòng chọn Khoản Thu / Khoản Chi trong danh sách.");
        if (method is not ("CASH" or "BANK"))
            throw new InvalidOperationException("Nguồn quỹ thanh toán phải là Tiền mặt hoặc Ngân hàng.");
        if (amountVnd <= 0)
            throw new InvalidOperationException("Số tiền giao dịch phải lớn hơn 0 ₫.");

        string paidSql;
        if (string.IsNullOrWhiteSpace(paidAt))
        {
            paidSql = VnDateTimeHelper.NowSql();
        }
        else if (VnDateTimeHelper.TryParseUserFilterInput(paidAt, false, out var parsedPaid, out _))
        {
            if (paidAt.Trim().Length <= 10)
                parsedPaid = parsedPaid.Date + VnDateTimeHelper.NowVn.TimeOfDay;
            paidSql = parsedPaid.ToString(VnDateTimeHelper.SqlFormat, CultureInfo.InvariantCulture);
        }
        else if (DateTime.TryParse(paidAt.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dtIso))
        {
            if (paidAt.Trim().Length <= 10)
                dtIso = dtIso.Date + VnDateTimeHelper.NowVn.TimeOfDay;
            paidSql = dtIso.ToString(VnDateTimeHelper.SqlFormat, CultureInfo.InvariantCulture);
        }
        else
        {
            paidSql = VnDateTimeHelper.NowSql();
        }

        return Tx((c, t) =>
        {
            var cat = QueryTx(c, t, "SELECT id, code, name, default_note, COALESCE(direction,'OUT') FROM expense_categories WHERE id=$id AND deleted_at IS NULL",
                r => (Id: L(r, 0), Code: S(r, 1), Name: S(r, 2), DefaultNote: S(r, 3), Dir: S(r, 4)), ("$id", categoryId)).SingleOrDefault();
            if (cat.Id == 0)
                throw new InvalidOperationException("Khoản Thu/Chi được chọn không tồn tại.");

            var effDir = cat.Dir == "IN" ? "IN" : "OUT";
            if (expectedDirection is "IN" or "OUT" && effDir != expectedDirection)
                throw new InvalidOperationException($"Khoản '{cat.Name}' thuộc nhóm {(effDir == "IN" ? "Khoản Thu (+)" : "Khoản Chi (−)")}, vui lòng chọn đúng khoản tương ứng với loại phiếu.");

            var dirWord = effDir == "IN" ? "Thu" : "Chi";
            long? effSup = supplierId is > 0 ? supplierId : null;
            long? effCust = customerId is > 0 ? customerId : null;
            long? effSeller = sellerId is > 0 ? sellerId : null;
            long? effEmp = employeeId is > 0 ? employeeId : null;
            long? effOrd = orderId is > 0 ? orderId : null;
            long? effInv = invoiceId is > 0 ? invoiceId : null;

            string resolvedPayee = (payeeName ?? "").Trim();
            string resolvedRef = (referenceDoc ?? "").Trim();
            string resolvedNotes = (notes ?? "").Trim();

            if (effInv.HasValue)
            {
                var invRow = QueryTx(c, t, @"SELECT i.id, i.invoice_no, i.invoice_type, i.status, COALESCE(i.is_locked,0),
                        i.supplier_id, i.customer_id, i.v7_order_id,
                        i.amount_vnd - COALESCE(i.offset_vnd,0) - COALESCE((SELECT SUM(allocated_vnd) FROM payment_allocations WHERE invoice_id=i.id AND deleted_at IS NULL AND ($editPid IS NULL OR payment_id<>$editPid)), 0) AS rem_bal,
                        COALESCE(cu.name, s.name, o.installer, CASE WHEN INSTR(i.notes,' — ')>0 THEN SUBSTR(i.notes,1,INSTR(i.notes,' — ')-1) ELSE i.notes END, '')
                    FROM invoices i
                    LEFT JOIN customers cu ON cu.id=i.customer_id
                    LEFT JOIN suppliers s ON s.id=i.supplier_id
                    LEFT JOIN v7_orders o ON o.id=i.v7_order_id
                    WHERE i.id=$inv AND i.deleted_at IS NULL",
                    r => (Id: L(r, 0), No: S(r, 1), Type: S(r, 2), Status: S(r, 3), Locked: L(r, 4) == 1,
                          SupId: r.IsDBNull(5) ? (long?)null : L(r, 5),
                          CustId: r.IsDBNull(6) ? (long?)null : L(r, 6),
                          OrdId: r.IsDBNull(7) ? (long?)null : L(r, 7),
                          MaxRem: L(r, 8), Partner: S(r, 9)),
                    ("$inv", effInv.Value), ("$editPid", id is > 0 ? id.Value : null)).SingleOrDefault();

                if (invRow.Id == 0 || invRow.Status == "VOID")
                    throw new InvalidOperationException("Chứng từ công nợ được chọn không hợp lệ.");
                var invIsReceivable = invRow.Type is "SALE" or "RENEWAL";
                if (effDir == "IN" && !invIsReceivable)
                    throw new InvalidOperationException($"Phiếu Thu không thể cấn trừ vào chứng từ phải trả {invRow.No}.");
                if (effDir == "OUT" && invIsReceivable)
                    throw new InvalidOperationException($"Phiếu Chi không thể cấn trừ vào chứng từ phải thu {invRow.No}.");
                if (invRow.Locked && !IsMainDeveloper(c, t))
                    throw new InvalidOperationException($"Chứng từ {invRow.No} đã chốt số / khóa sổ.");
                if (amountVnd > invRow.MaxRem)
                    throw new InvalidOperationException($"Số tiền {dirWord.ToLowerInvariant()} ({amountVnd:N0} ₫) vượt số dư còn nợ của chứng từ {invRow.No} ({Math.Max(0, invRow.MaxRem):N0} ₫). Vui lòng nhập ≤ {Math.Max(0, invRow.MaxRem):N0} ₫ hoặc chọn 'Không cấn trừ chứng từ công nợ'.");

                effSup ??= invRow.SupId;
                effCust ??= invRow.CustId;
                effOrd ??= invRow.OrdId;
                if (string.IsNullOrWhiteSpace(resolvedPayee)) resolvedPayee = invRow.Partner;
                if (string.IsNullOrWhiteSpace(resolvedRef)) resolvedRef = invRow.No;
                if (string.IsNullOrWhiteSpace(resolvedNotes)) resolvedNotes = $"{dirWord} thanh toán chứng từ {invRow.No} ({cat.Name})";
            }

            if (string.IsNullOrWhiteSpace(resolvedPayee))
            {
                if (effCust.HasValue) resolvedPayee = QueryTx(c, t, "SELECT name FROM customers WHERE id=$id", r => S(r, 0), ("$id", effCust.Value)).FirstOrDefault() ?? "";
                else if (effSup.HasValue) resolvedPayee = QueryTx(c, t, "SELECT name FROM suppliers WHERE id=$id", r => S(r, 0), ("$id", effSup.Value)).FirstOrDefault() ?? "";
                else if (effEmp.HasValue) resolvedPayee = QueryTx(c, t, "SELECT full_name FROM employees WHERE id=$id", r => S(r, 0), ("$id", effEmp.Value)).FirstOrDefault() ?? "";
                else if (effSeller.HasValue) resolvedPayee = QueryTx(c, t, "SELECT code||' — '||full_name FROM v7_sellers WHERE id=$id", r => S(r, 0), ("$id", effSeller.Value)).FirstOrDefault() ?? "";
            }
            if (string.IsNullOrWhiteSpace(resolvedRef) && effOrd.HasValue)
            {
                resolvedRef = QueryTx(c, t, "SELECT code FROM v7_orders WHERE id=$id", r => S(r, 0), ("$id", effOrd.Value)).FirstOrDefault() ?? "";
            }
            if (string.IsNullOrWhiteSpace(resolvedNotes))
            {
                resolvedNotes = !string.IsNullOrWhiteSpace(cat.DefaultNote) ? cat.DefaultNote : cat.Name;
            }

            if (id is > 0)
            {
                var curPay = QueryTx(c, t, "SELECT id, payment_no, direction, COALESCE(is_locked,0) FROM payments WHERE id=$id AND deleted_at IS NULL",
                    r => (Id: L(r, 0), No: S(r, 1), Dir: S(r, 2), Locked: L(r, 3) == 1), ("$id", id.Value)).SingleOrDefault();
                if (curPay.Id == 0) throw new InvalidOperationException("Không tìm thấy phiếu Thu/Chi.");
                if (curPay.Locked && !IsMainDeveloper(c, t))
                    throw new InvalidOperationException($"Phiếu {curPay.No} đã chốt số / khóa sổ, cần mở khóa trước khi chỉnh sửa.");

                var oldInvIds = QueryTx(c, t, "SELECT invoice_id FROM payment_allocations WHERE payment_id=$p AND deleted_at IS NULL", r => L(r, 0), ("$p", curPay.Id));
                if (IsMainDeveloper(c, t))
                    Exec(c, t, "DELETE FROM payment_allocations WHERE payment_id=$p", ("$p", curPay.Id));
                else
                    Exec(c, t, "UPDATE payment_allocations SET deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE payment_id=$p AND deleted_at IS NULL", ("$p", curPay.Id));

                foreach (var oldInvId in oldInvIds.Distinct())
                    RecalculateInvoiceSettlementStatus(c, t, oldInvId);

                var nextPayNo = curPay.No;
                if (curPay.Dir != effDir)
                {
                    if (effDir == "IN" && nextPayNo.StartsWith("PC-", StringComparison.OrdinalIgnoreCase))
                        nextPayNo = "PT-" + nextPayNo[3..];
                    else if (effDir == "OUT" && nextPayNo.StartsWith("PT-", StringComparison.OrdinalIgnoreCase))
                        nextPayNo = "PC-" + nextPayNo[3..];
                }

                Exec(c, t, @"UPDATE payments SET
                        payment_no=$no,
                        direction=$dir,
                        paid_at=$paid,
                        method=$m,
                        amount_vnd=$amt,
                        notes=$notes,
                        expense_category_id=$cat,
                        supplier_id=$sup,
                        customer_id=$cust,
                        seller_id=$sel,
                        employee_id=$emp,
                        v7_order_id=$ord,
                        payee_name=$payee,
                        reference_doc=$ref
                    WHERE id=$id",
                    ("$no", nextPayNo), ("$dir", effDir),
                    ("$paid", paidSql), ("$m", method), ("$amt", amountVnd), ("$notes", resolvedNotes),
                    ("$cat", cat.Id), ("$sup", effSup), ("$cust", effCust), ("$sel", effSeller),
                    ("$emp", effEmp), ("$ord", effOrd), ("$payee", resolvedPayee), ("$ref", resolvedRef),
                    ("$id", curPay.Id));

                if (effInv.HasValue)
                {
                    Exec(c, t, "INSERT INTO payment_allocations(payment_id,invoice_id,allocated_vnd) VALUES($p,$i,$a)",
                        ("$p", curPay.Id), ("$i", effInv.Value), ("$a", amountVnd));
                    RecalculateInvoiceSettlementStatus(c, t, effInv.Value);
                }

                Log(c, t, "UPDATE_CASHBOOK", "PAYMENT", curPay.Id, $"{nextPayNo} [{cat.Name}]: {amountVnd:N0} VND ({method}) — {resolvedPayee}");
                return curPay.Id;
            }
            else
            {
                var payNo = (effDir == "IN" ? "PT-" : "PC-") + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                Exec(c, t, @"INSERT INTO payments(
                        payment_no,direction,paid_at,method,amount_vnd,notes,
                        expense_category_id,supplier_id,customer_id,seller_id,employee_id,v7_order_id,payee_name,reference_doc)
                    VALUES($no,$dir,$paid,$m,$amt,$notes,$cat,$sup,$cust,$sel,$emp,$ord,$payee,$ref)",
                    ("$no", payNo), ("$dir", effDir), ("$paid", paidSql), ("$m", method), ("$amt", amountVnd), ("$notes", resolvedNotes),
                    ("$cat", cat.Id), ("$sup", effSup), ("$cust", effCust), ("$sel", effSeller),
                    ("$emp", effEmp), ("$ord", effOrd), ("$payee", resolvedPayee), ("$ref", resolvedRef));
                var newPayId = N(c, t, "SELECT last_insert_rowid()");

                if (effInv.HasValue)
                {
                    Exec(c, t, "INSERT INTO payment_allocations(payment_id,invoice_id,allocated_vnd) VALUES($p,$i,$a)",
                        ("$p", newPayId), ("$i", effInv.Value), ("$a", amountVnd));
                    RecalculateInvoiceSettlementStatus(c, t, effInv.Value);
                }

                Log(c, t, "CREATE_CASHBOOK", "PAYMENT", newPayId, $"{payNo} [{cat.Name}]: {amountVnd:N0} VND ({method}) — {resolvedPayee} · {resolvedNotes}");
                return newPayId;
            }
        });
    }

    public void SetExpenseLock(long paymentId, bool locked)
    {
        Tx((c, t) =>
        {
            var p = QueryTx(c, t, "SELECT id, payment_no, direction FROM payments WHERE id=$id AND deleted_at IS NULL",
                r => (Id: L(r, 0), No: S(r, 1), Dir: S(r, 2)), ("$id", paymentId)).SingleOrDefault();
            if (p.Id == 0) throw new InvalidOperationException("Không tìm thấy phiếu Thu/Chi.");
            Exec(c, t, "UPDATE payments SET is_locked=$l WHERE id=$id", ("$l", locked ? 1 : 0), ("$id", p.Id));
            Log(c, t, locked ? "LOCK_PAYMENT" : "UNLOCK_PAYMENT", "PAYMENT", p.Id, $"{(locked ? "Chốt số" : "Mở khóa")} phiếu {(p.Dir == "IN" ? "thu" : "chi")} {p.No}");
            return 0;
        });
    }

    public string DeleteExpenseVoucher(long paymentId)
    {
        return DeleteCashBookPayment(paymentId);
    }

    public string UpdateCashBookPayment(long paymentId, string method, long amountVnd, string? paidAt, string partnerName, string notes, long? categoryId = null)
    {
        if (method is not ("CASH" or "BANK"))
            throw new InvalidOperationException("Nguồn quỹ phải là Tiền mặt hoặc Ngân hàng.");
        if (amountVnd <= 0)
            throw new InvalidOperationException("Số tiền giao dịch phải lớn hơn 0 ₫.");

        string paidSql;
        if (string.IsNullOrWhiteSpace(paidAt))
            paidSql = VnDateTimeHelper.NowSql();
        else if (VnDateTimeHelper.TryParseUserFilterInput(paidAt, false, out var parsed, out _))
        {
            if (paidAt.Trim().Length <= 10) parsed = parsed.Date + VnDateTimeHelper.NowVn.TimeOfDay;
            paidSql = parsed.ToString(VnDateTimeHelper.SqlFormat, CultureInfo.InvariantCulture);
        }
        else if (DateTime.TryParse(paidAt.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dtIso))
        {
            if (paidAt.Trim().Length <= 10) dtIso = dtIso.Date + VnDateTimeHelper.NowVn.TimeOfDay;
            paidSql = dtIso.ToString(VnDateTimeHelper.SqlFormat, CultureInfo.InvariantCulture);
        }
        else
            paidSql = VnDateTimeHelper.NowSql();

        return Tx((c, t) =>
        {
            var cur = QueryTx(c, t, "SELECT id, payment_no, direction, COALESCE(is_locked,0), expense_category_id FROM payments WHERE id=$id AND deleted_at IS NULL",
                r => (Id: L(r, 0), No: S(r, 1), Dir: S(r, 2), Locked: L(r, 3) == 1, CatId: r.IsDBNull(4) ? (long?)null : L(r, 4)), ("$id", paymentId)).SingleOrDefault();
            if (cur.Id == 0) throw new InvalidOperationException("Không tìm thấy phiếu Sổ quỹ.");
            var isMain = IsMainDeveloper(c, t);
            if (cur.Locked && !isMain)
                throw new InvalidOperationException($"Phiếu {cur.No} đã chốt số / khóa sổ, vui lòng mở khóa trước khi chỉnh sửa.");

            var alloc = QueryTx(c, t, "SELECT id, invoice_id FROM payment_allocations WHERE payment_id=$p AND deleted_at IS NULL LIMIT 1",
                r => (Id: L(r, 0), InvId: L(r, 1)), ("$p", cur.Id)).FirstOrDefault();

            if (alloc.InvId > 0)
            {
                var invCheck = QueryTx(c, t, @"SELECT invoice_no, COALESCE(is_locked,0),
                        amount_vnd - COALESCE(offset_vnd,0) - COALESCE((SELECT SUM(allocated_vnd) FROM payment_allocations WHERE invoice_id=invoices.id AND deleted_at IS NULL AND payment_id<>$p), 0)
                    FROM invoices WHERE id=$inv AND deleted_at IS NULL",
                    r => (No: S(r, 0), Locked: L(r, 1) == 1, MaxAllowed: L(r, 2)),
                    ("$p", cur.Id), ("$inv", alloc.InvId)).SingleOrDefault();
                if (invCheck.Locked && !isMain)
                    throw new InvalidOperationException($"Chứng từ liên kết {invCheck.No} đã chốt số, cần mở khóa chứng từ trước khi sửa phiếu thu/chi.");
                if (amountVnd > invCheck.MaxAllowed)
                    throw new InvalidOperationException($"Số tiền ({amountVnd:N0} ₫) vượt số dư tối đa của chứng từ {invCheck.No} ({Math.Max(0, invCheck.MaxAllowed):N0} ₫).");

                Exec(c, t, "UPDATE payment_allocations SET allocated_vnd=$a WHERE id=$aid", ("$a", amountVnd), ("$aid", alloc.Id));
            }

            var nextCatId = categoryId is > 0 ? categoryId : cur.CatId;
            Exec(c, t, "UPDATE payments SET method=$m, amount_vnd=$a, paid_at=$paid, payee_name=$payee, notes=$notes, expense_category_id=$cat WHERE id=$id",
                ("$m", method), ("$a", amountVnd), ("$paid", paidSql), ("$payee", (partnerName ?? "").Trim()), ("$notes", (notes ?? "").Trim()), ("$cat", nextCatId), ("$id", cur.Id));

            if (alloc.InvId > 0)
                RecalculateInvoiceSettlementStatus(c, t, alloc.InvId);

            Log(c, t, "UPDATE", "PAYMENT", cur.Id, $"Cập nhật phiếu {(cur.Dir == "IN" ? "Thu" : "Chi")} {cur.No}: {amountVnd:N0} VND ({method})");
            return $"Đã cập nhật phiếu {(cur.Dir == "IN" ? "Thu" : "Chi")} {cur.No} ({amountVnd:N0} ₫) và đồng bộ Sổ quỹ / Công nợ.";
        });
    }

    public string DeleteCashBookPayment(long paymentId)
    {
        return Tx((c, t) =>
        {
            if (!CanCancelFinancePayment(c, t, ActorId))
                throw new UnauthorizedAccessException("Tài khoản không được cấp quyền Hủy / Xóa phiếu Thu-Chi (Chỉ dành cho Kế toán, Owner, Admin hoặc Role được chỉ định).");

            var cur = QueryTx(c, t, "SELECT id, payment_no, direction, amount_vnd, COALESCE(is_locked,0) FROM payments WHERE id=$id AND deleted_at IS NULL",
                r => (Id: L(r, 0), No: S(r, 1), Dir: S(r, 2), Amt: L(r, 3), Locked: L(r, 4) == 1), ("$id", paymentId)).SingleOrDefault();
            if (cur.Id == 0) throw new InvalidOperationException("Không tìm thấy phiếu Sổ quỹ.");
            var isMain = IsMainDeveloper(c, t);
            if (cur.Locked && !isMain)
                throw new InvalidOperationException($"Phiếu {cur.No} đã chốt số / khóa sổ, không thể xóa.");

            var linkedInvIds = QueryTx(c, t, "SELECT invoice_id FROM payment_allocations WHERE payment_id=$p AND deleted_at IS NULL", r => L(r, 0), ("$p", cur.Id));
            foreach (var invId in linkedInvIds.Distinct())
            {
                var invLocked = N(c, t, "SELECT COALESCE(is_locked,0) FROM invoices WHERE id=$i", ("$i", invId)) == 1;
                if (invLocked && !isMain)
                    throw new InvalidOperationException("Chứng từ công nợ gắn với phiếu này đã chốt số, cần mở khóa trước khi xóa phiếu thu/chi.");
            }

            var label = cur.Dir == "IN" ? "Phiếu Thu" : "Phiếu Chi";
            if (isMain)
            {
                Exec(c, t, "DELETE FROM payment_allocations WHERE payment_id=$p", ("$p", cur.Id));
                Exec(c, t, "DELETE FROM payments WHERE id=$p", ("$p", cur.Id));
                foreach (var invId in linkedInvIds.Distinct())
                    RecalculateInvoiceSettlementStatus(c, t, invId);
                return $"Đã xóa cứng {label} {cur.No} ({cur.Amt:N0} ₫) và cập nhật lại Sổ quỹ / Công nợ liên quan.";
            }
            else
            {
                var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
                Exec(c, t, "UPDATE payment_allocations SET deleted_at=$now, deleted_by=$actor WHERE payment_id=$p AND deleted_at IS NULL",
                    ("$now", now), ("$actor", ActorId > 0 ? ActorId : null), ("$p", cur.Id));
                Exec(c, t, "UPDATE payments SET deleted_at=$now, deleted_by=$actor WHERE id=$p",
                    ("$now", now), ("$actor", ActorId > 0 ? ActorId : null), ("$p", cur.Id));
                foreach (var invId in linkedInvIds.Distinct())
                    RecalculateInvoiceSettlementStatus(c, t, invId);
                Log(c, t, "DELETE", "PAYMENT", cur.Id, $"Xóa mềm {label} {cur.No} ({cur.Amt:N0} VND)");
                return $"Đã xóa {label} {cur.No} ({cur.Amt:N0} ₫) khỏi Sổ quỹ và khôi phục số dư chứng từ công nợ liên quan.";
            }
        });
    }

    public List<InvoiceSettlementItemVm> GetInvoiceSettlementItems(long invoiceId)
    {
        if (invoiceId <= 0) return [];
        using var c = Open();
        var inv = Query(c, @"SELECT id, invoice_no, invoice_type, amount_vnd, COALESCE(offset_vnd,0), status, COALESCE(notes,'')
            FROM invoices WHERE id=$id AND deleted_at IS NULL",
            r => (Id: L(r, 0), No: S(r, 1), Type: S(r, 2), Total: L(r, 3), Offset: L(r, 4), Status: S(r, 5), Notes: S(r, 6)),
            ("$id", invoiceId)).SingleOrDefault();
        if (inv.Id == 0) return [];

        var items = Query(c, @"SELECT pa.id, p.id, p.payment_no, p.direction, p.method, pa.allocated_vnd,
                CASE
                  WHEN length(trim(COALESCE(p.paid_at,''))) > 10 THEN replace(substr(trim(p.paid_at),1,19),'T',' ')
                  ELSE trim(COALESCE(p.paid_at,'')) || ' 00:00:00'
                END,
                COALESCE(ec.name, CASE WHEN p.direction='IN' THEN 'Phiếu Thu công nợ' ELSE 'Phiếu Chi công nợ' END),
                COALESCE(p.notes, ''),
                COALESCE(p.is_locked, 0)
            FROM payment_allocations pa
            JOIN payments p ON p.id=pa.payment_id AND p.deleted_at IS NULL
            LEFT JOIN expense_categories ec ON ec.id=p.expense_category_id
            WHERE pa.invoice_id=$inv AND pa.deleted_at IS NULL
            ORDER BY p.id DESC",
            r => new InvoiceSettlementItemVm(
                "ALLOCATION",
                L(r, 1),
                L(r, 0),
                S(r, 2),
                S(r, 3),
                S(r, 4),
                L(r, 5),
                VnDateTimeHelper.FormatDisplay(S(r, 6), false),
                S(r, 7),
                S(r, 8),
                L(r, 9) == 1),
            ("$inv", invoiceId));

        if (inv.Offset > 0)
        {
            items.Add(new InvoiceSettlementItemVm(
                "OFFSET",
                0,
                0,
                "CẤN TRỪ TRỰC TIẾP",
                inv.Type is "SALE" or "RENEWAL" ? "IN" : "OUT",
                "OFFSET",
                inv.Offset,
                "—",
                "Khoản cấn trừ trực tiếp trên chứng từ (Không qua Sổ quỹ)",
                "Cấn trừ thu hộ / bù trừ trực tiếp trên hóa đơn",
                false));
        }

        var allocSum = items.Where(x => x.ItemKind == "ALLOCATION").Sum(x => x.AmountVnd);
        var zeroSettled = inv.Status == "PAID" ? Math.Max(0, inv.Total - allocSum - inv.Offset) : 0;
        if (zeroSettled > 0)
        {
            items.Add(new InvoiceSettlementItemVm(
                "ZERO_SETTLE",
                0,
                0,
                "CHỐT TẤT TOÁN = 0",
                inv.Type is "SALE" or "RENEWAL" ? "IN" : "OUT",
                "SETTLE",
                zeroSettled,
                "—",
                "Tất toán nhanh đưa công nợ về 0 ₫ (Không qua Sổ quỹ)",
                "Đã bấm nút '✓ Chốt = 0' để đóng công nợ kỳ cũ",
                false));
        }

        return items;
    }

    public string CancelInvoiceDirectOffsetOrSettle(long invoiceId, string reason, long actorOverride = 0)
    {
        var cleanReason = (reason ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanReason))
            throw new InvalidOperationException("Vui lòng nhập lý do hủy cấn trừ / hoàn tác tất toán để lưu vết kiểm toán.");

        var effActor = actorOverride > 0 ? actorOverride : ActorId;
        var prevActor = ActorId;
        if (effActor > 0) ActorId = effActor;
        try
        {
            return Tx((c, t) =>
            {
                if (!CanCancelFinancePayment(c, t, effActor))
                    throw new UnauthorizedAccessException("Tài khoản không được cấp quyền Hủy / Thu hồi đã thu-chi công nợ (Chỉ dành cho Kế toán, Owner, Admin hoặc Role được chỉ định).");

                var inv = QueryTx(c, t, @"SELECT id, invoice_no, amount_vnd, COALESCE(offset_vnd,0), status, COALESCE(is_locked,0), COALESCE(notes,'')
                    FROM invoices WHERE id=$id AND deleted_at IS NULL",
                    r => (Id: L(r, 0), No: S(r, 1), Total: L(r, 2), Offset: L(r, 3), Status: S(r, 4), Locked: L(r, 5) == 1, Notes: S(r, 6)),
                    ("$id", invoiceId)).SingleOrDefault();
                if (inv.Id == 0 || inv.Status == "VOID")
                    throw new InvalidOperationException("Không tìm thấy chứng từ công nợ hợp lệ.");

                var isMain = IsMainDeveloper(c, t, effActor);
                if (inv.Locked && !isMain)
                    throw new InvalidOperationException($"Chứng từ {inv.No} đang khóa sổ Kế toán. Vui lòng bấm '🔓 Mở khóa' trước khi hủy đã thu/chi.");

                var allocSum = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$id AND deleted_at IS NULL", ("$id", inv.Id));
                var oldPaidEffective = inv.Status == "PAID" ? inv.Total : allocSum + inv.Offset;
                var cancelledAmt = Math.Max(0, oldPaidEffective - allocSum);
                if (cancelledAmt <= 0 && inv.Offset <= 0)
                    throw new InvalidOperationException("Chứng từ này không có khoản cấn trừ trực tiếp hay chốt = 0 để hủy.");

                var nextStatus = inv.Total <= 0 ? "PAID" : (allocSum <= 0 ? "OPEN" : (allocSum >= inv.Total ? "PAID" : "PARTIAL"));
                var stamp = VnDateTimeHelper.NowVn.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
                var noteSuffix = $"[Hủy cấn trừ/tất toán {stamp}: -{cancelledAmt:N0} ₫ · Lý do: {cleanReason}]";
                var nextNotes = string.IsNullOrWhiteSpace(inv.Notes) ? noteSuffix : $"{inv.Notes} · {noteSuffix}";

                Exec(c, t, "UPDATE invoices SET offset_vnd=0, status=$st, notes=$notes WHERE id=$id",
                    ("$st", nextStatus), ("$notes", nextNotes), ("$id", inv.Id));

                var newRem = Math.Max(0, inv.Total - allocSum);
                Log(c, t, "CANCEL_INVOICE_OFFSET", "INVOICE", inv.Id,
                    $"Hủy cấn trừ / tất toán chứng từ {inv.No}: Đã thu/chi {oldPaidEffective:N0} → {allocSum:N0} VND (Còn nợ: {newRem:N0} VND) · Lý do: {cleanReason}");
                return $"Đã hủy khoản cấn trừ / tất toán {cancelledAmt:N0} ₫ trên chứng từ {inv.No}. Đã thu/chi hiện tại: {allocSum:N0} ₫ · Còn nợ: {newRem:N0} ₫.";
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public string CancelOrRecallInvoicePayment(
        long invoiceId,
        long paymentId,
        string mode,
        string refundMethod,
        long recallAmountVnd,
        string reason,
        long actorOverride = 0)
    {
        var cleanReason = (reason ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanReason))
            throw new InvalidOperationException("Vui lòng nhập lý do hủy / thu hồi phiếu thanh toán để lưu vết kiểm toán.");

        var normMode = string.Equals(mode, "PARTNER_REFUND", StringComparison.OrdinalIgnoreCase) ? "PARTNER_REFUND" : "VOID_VOUCHER";
        var effMethod = string.Equals(refundMethod, "CASH", StringComparison.OrdinalIgnoreCase) ? "CASH" : "BANK";
        var effActor = actorOverride > 0 ? actorOverride : ActorId;
        var prevActor = ActorId;
        if (effActor > 0) ActorId = effActor;
        try
        {
            return Tx((c, t) =>
            {
                if (!CanCancelFinancePayment(c, t, effActor))
                    throw new UnauthorizedAccessException("Tài khoản không được cấp quyền Hủy / Thu hồi đã thu-chi công nợ (Chỉ dành cho Kế toán, Owner, Admin hoặc Role được chỉ định).");

                var inv = QueryTx(c, t, @"SELECT i.id, i.invoice_no, i.invoice_type, i.amount_vnd, COALESCE(i.offset_vnd,0), i.status, COALESCE(i.is_locked,0),
                        i.supplier_id, i.customer_id, i.v7_order_id,
                        COALESCE(cu.name, s.name, o.installer, CASE WHEN INSTR(i.notes,' — ')>0 THEN SUBSTR(i.notes,1,INSTR(i.notes,' — ')-1) ELSE i.notes END, '')
                    FROM invoices i
                    LEFT JOIN customers cu ON cu.id=i.customer_id
                    LEFT JOIN suppliers s ON s.id=i.supplier_id
                    LEFT JOIN v7_orders o ON o.id=i.v7_order_id
                    WHERE i.id=$id AND i.deleted_at IS NULL",
                    r => (Id: L(r, 0), No: S(r, 1), Type: S(r, 2), Total: L(r, 3), Offset: L(r, 4), Status: S(r, 5), Locked: L(r, 6) == 1,
                          SupId: r.IsDBNull(7) ? (long?)null : L(r, 7),
                          CustId: r.IsDBNull(8) ? (long?)null : L(r, 8),
                          OrdId: r.IsDBNull(9) ? (long?)null : L(r, 9),
                          Partner: S(r, 10)),
                    ("$id", invoiceId)).SingleOrDefault();
                if (inv.Id == 0 || inv.Status == "VOID")
                    throw new InvalidOperationException("Không tìm thấy chứng từ công nợ hợp lệ.");

                var isMain = IsMainDeveloper(c, t, effActor);
                if (inv.Locked && !isMain)
                    throw new InvalidOperationException($"Chứng từ {inv.No} đang khóa sổ Kế toán. Vui lòng bấm '🔓 Mở khóa' trước khi hủy hoặc thu hồi thanh toán.");

                var alloc = QueryTx(c, t, @"SELECT pa.id, pa.allocated_vnd, p.payment_no, p.direction, p.amount_vnd, COALESCE(p.is_locked,0)
                    FROM payment_allocations pa
                    JOIN payments p ON p.id=pa.payment_id AND p.deleted_at IS NULL
                    WHERE pa.invoice_id=$inv AND pa.payment_id=$p AND pa.deleted_at IS NULL
                    LIMIT 1",
                    r => (AllocId: L(r, 0), AllocAmt: L(r, 1), PayNo: S(r, 2), Dir: S(r, 3), PayAmt: L(r, 4), PayLocked: L(r, 5) == 1),
                    ("$inv", inv.Id), ("$p", paymentId)).SingleOrDefault();
                if (alloc.AllocId == 0)
                    throw new InvalidOperationException("Không tìm thấy khoản phân bổ thanh toán trên chứng từ này.");
                if (alloc.PayLocked && !isMain)
                    throw new InvalidOperationException($"Phiếu {alloc.PayNo} đã khóa sổ trong Sổ quỹ. Vui lòng mở khóa phiếu trước.");

                var effRecall = recallAmountVnd <= 0 || recallAmountVnd >= alloc.AllocAmt ? alloc.AllocAmt : recallAmountVnd;
                var nowUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

                // Nếu trước đó chứng từ đang ở trạng thái PAID do kết hợp '✓ Chốt = 0', đưa về trạng thái mở trước khi tính lại
                if (inv.Status == "PAID")
                    Exec(c, t, "UPDATE invoices SET status='PARTIAL' WHERE id=$id", ("$id", inv.Id));

                if (normMode == "VOID_VOUCHER")
                {
                    if (effRecall >= alloc.AllocAmt)
                    {
                        if (isMain)
                            Exec(c, t, "DELETE FROM payment_allocations WHERE id=$aid", ("$aid", alloc.AllocId));
                        else
                            Exec(c, t, "UPDATE payment_allocations SET deleted_at=$now, deleted_by=$actor WHERE id=$aid",
                                ("$now", nowUtc), ("$actor", effActor > 0 ? effActor : null), ("$aid", alloc.AllocId));

                        var otherAllocs = N(c, t, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p AND deleted_at IS NULL", ("$p", paymentId));
                        if (otherAllocs == 0)
                        {
                            if (isMain)
                                Exec(c, t, "DELETE FROM payments WHERE id=$p", ("$p", paymentId));
                            else
                                Exec(c, t, "UPDATE payments SET deleted_at=$now, deleted_by=$actor, notes=COALESCE(notes,'') || ' [Đã hủy: ' || $reason || ']' WHERE id=$p",
                                    ("$now", nowUtc), ("$actor", effActor > 0 ? effActor : null), ("$reason", cleanReason), ("$p", paymentId));
                        }
                        else if (alloc.PayAmt > effRecall)
                        {
                            Exec(c, t, "UPDATE payments SET amount_vnd=amount_vnd-$r WHERE id=$p", ("$r", effRecall), ("$p", paymentId));
                        }
                    }
                    else
                    {
                        var nextAlloc = alloc.AllocAmt - effRecall;
                        var nextPayAmt = Math.Max(nextAlloc, alloc.PayAmt - effRecall);
                        Exec(c, t, "UPDATE payment_allocations SET allocated_vnd=$na WHERE id=$aid", ("$na", nextAlloc), ("$aid", alloc.AllocId));
                        Exec(c, t, "UPDATE payments SET amount_vnd=$np, notes=COALESCE(notes,'') || ' [Giảm trừ hủy 1 phần -' || $rTxt || ' ₫: ' || $reason || ']' WHERE id=$p",
                            ("$np", nextPayAmt), ("$rTxt", effRecall.ToString("N0", CultureInfo.InvariantCulture)), ("$reason", cleanReason), ("$p", paymentId));
                    }

                    RecalculateInvoiceSettlementStatus(c, t, inv.Id);
                    var remPaid = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$id AND deleted_at IS NULL", ("$id", inv.Id)) + inv.Offset;
                    var remDebt = Math.Max(0, inv.Total - remPaid);
                    Log(c, t, "CANCEL_INVOICE_PAYMENT", "INVOICE", inv.Id,
                        $"Hủy phiếu {alloc.PayNo} (-{effRecall:N0} VND) trên chứng từ {inv.No} · Còn nợ mới: {remDebt:N0} VND · Lý do: {cleanReason}");
                    return $"Đã hủy {effRecall:N0} ₫ từ phiếu {alloc.PayNo} khỏi Sổ quỹ và khôi phục số dư Còn nợ của chứng từ {inv.No} lên {remDebt:N0} ₫.";
                }
                else
                {
                    // PARTNER_REFUND: Giữ nguyên phiếu gốc trên Sổ quỹ, gỡ/giảm phân bổ trên chứng từ công nợ và tự sinh phiếu đối ứng hoàn tiền
                    if (effRecall >= alloc.AllocAmt)
                    {
                        if (isMain)
                            Exec(c, t, "DELETE FROM payment_allocations WHERE id=$aid", ("$aid", alloc.AllocId));
                        else
                            Exec(c, t, "UPDATE payment_allocations SET deleted_at=$now, deleted_by=$actor WHERE id=$aid",
                                ("$now", nowUtc), ("$actor", effActor > 0 ? effActor : null), ("$aid", alloc.AllocId));
                    }
                    else
                    {
                        Exec(c, t, "UPDATE payment_allocations SET allocated_vnd=allocated_vnd-$r WHERE id=$aid",
                            ("$r", effRecall), ("$aid", alloc.AllocId));
                    }

                    var isReceivable = inv.Type is "SALE" or "RENEWAL";
                    var counterDir = isReceivable ? "OUT" : "IN";
                    var counterPrefix = counterDir == "IN" ? "PT-" : "PC-";
                    var counterNo = counterPrefix + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                    var catCode = counterDir == "IN" ? "THU_HOAN_NCC" : "CHI_KH_HOAN_TIEN";
                    var catId = N(c, t, "SELECT COALESCE((SELECT id FROM expense_categories WHERE code=$c AND deleted_at IS NULL LIMIT 1), (SELECT id FROM expense_categories WHERE direction=$d AND deleted_at IS NULL ORDER BY id LIMIT 1), 0)",
                        ("$c", catCode), ("$d", counterDir));
                    var counterNote = counterDir == "IN"
                        ? $"Thu hồi / Nhận hoàn lại tiền từ {inv.Partner} ({effRecall:N0} ₫ · từ phiếu {alloc.PayNo} · CT {inv.No}): {cleanReason}"
                        : $"Chi hoàn lại tiền cho {inv.Partner} ({effRecall:N0} ₫ · từ phiếu {alloc.PayNo} · CT {inv.No}): {cleanReason}";

                    Exec(c, t, @"INSERT INTO payments(
                            payment_no,direction,paid_at,method,amount_vnd,notes,
                            expense_category_id,supplier_id,customer_id,v7_order_id,payee_name,reference_doc)
                        VALUES($no,$dir,datetime('now','+7 hours'),$m,$amt,$notes,$cat,$sup,$cust,$ord,$payee,$ref)",
                        ("$no", counterNo), ("$dir", counterDir), ("$m", effMethod), ("$amt", effRecall), ("$notes", counterNote),
                        ("$cat", catId > 0 ? catId : null), ("$sup", inv.SupId), ("$cust", inv.CustId), ("$ord", inv.OrdId),
                        ("$payee", inv.Partner), ("$ref", inv.No));

                    RecalculateInvoiceSettlementStatus(c, t, inv.Id);
                    var remPaid = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$id AND deleted_at IS NULL", ("$id", inv.Id)) + inv.Offset;
                    var remDebt = Math.Max(0, inv.Total - remPaid);
                    Log(c, t, "RECALL_REFUND_PAYMENT", "INVOICE", inv.Id,
                        $"Thu hồi / Hoàn tiền {effRecall:N0} VND từ phiếu {alloc.PayNo} trên chứng từ {inv.No} → Sinh phiếu đối ứng {counterNo} ({effMethod}) · Còn nợ mới: {remDebt:N0} VND · Lý do: {cleanReason}");
                    return $"Đã thu hồi {effRecall:N0} ₫ trên chứng từ {inv.No} (khôi phục Còn nợ = {remDebt:N0} ₫) và tự động ghi phiếu hoàn tiền đối ứng {counterNo} vào Sổ quỹ {(effMethod == "CASH" ? "Tiền mặt" : "Ngân hàng")}.";
                }
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public string ResetAllInvoiceSettlementsToZero(
        long invoiceId,
        bool recordPartnerRefundVoucher,
        string refundMethod,
        string reason,
        long actorOverride = 0)
    {
        var cleanReason = (reason ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanReason))
            throw new InvalidOperationException("Vui lòng nhập lý do hủy / đưa Đã thu-chi về 0 ₫ để lưu vết kiểm toán.");

        var effMethod = string.Equals(refundMethod, "CASH", StringComparison.OrdinalIgnoreCase) ? "CASH" : "BANK";
        var effActor = actorOverride > 0 ? actorOverride : ActorId;
        var prevActor = ActorId;
        if (effActor > 0) ActorId = effActor;
        try
        {
            return Tx((c, t) =>
            {
                if (!CanCancelFinancePayment(c, t, effActor))
                    throw new UnauthorizedAccessException("Tài khoản không được cấp quyền Hủy / Thu hồi đã thu-chi công nợ (Chỉ dành cho Kế toán, Owner, Admin hoặc Role được chỉ định).");

                var inv = QueryTx(c, t, @"SELECT i.id, i.invoice_no, i.invoice_type, i.amount_vnd, COALESCE(i.offset_vnd,0), i.status, COALESCE(i.is_locked,0),
                        i.supplier_id, i.customer_id, i.v7_order_id, COALESCE(i.notes,''),
                        COALESCE(cu.name, s.name, o.installer, CASE WHEN INSTR(i.notes,' — ')>0 THEN SUBSTR(i.notes,1,INSTR(i.notes,' — ')-1) ELSE i.notes END, '')
                    FROM invoices i
                    LEFT JOIN customers cu ON cu.id=i.customer_id
                    LEFT JOIN suppliers s ON s.id=i.supplier_id
                    LEFT JOIN v7_orders o ON o.id=i.v7_order_id
                    WHERE i.id=$id AND i.deleted_at IS NULL",
                    r => (Id: L(r, 0), No: S(r, 1), Type: S(r, 2), Total: L(r, 3), Offset: L(r, 4), Status: S(r, 5), Locked: L(r, 6) == 1,
                          SupId: r.IsDBNull(7) ? (long?)null : L(r, 7),
                          CustId: r.IsDBNull(8) ? (long?)null : L(r, 8),
                          OrdId: r.IsDBNull(9) ? (long?)null : L(r, 9),
                          Notes: S(r, 10), Partner: S(r, 11)),
                    ("$id", invoiceId)).SingleOrDefault();
                if (inv.Id == 0 || inv.Status == "VOID")
                    throw new InvalidOperationException("Không tìm thấy chứng từ công nợ hợp lệ.");

                var isMain = IsMainDeveloper(c, t, effActor);
                if (inv.Locked && !isMain)
                    throw new InvalidOperationException($"Chứng từ {inv.No} đang khóa sổ Kế toán. Vui lòng bấm '🔓 Mở khóa' trước khi đưa Đã thu/chi về 0 ₫.");

                var allocs = QueryTx(c, t, @"SELECT pa.id, pa.payment_id, pa.allocated_vnd, p.payment_no, COALESCE(p.is_locked,0)
                    FROM payment_allocations pa
                    JOIN payments p ON p.id=pa.payment_id AND p.deleted_at IS NULL
                    WHERE pa.invoice_id=$inv AND pa.deleted_at IS NULL",
                    r => (AllocId: L(r, 0), PayId: L(r, 1), Amt: L(r, 2), PayNo: S(r, 3), PayLocked: L(r, 4) == 1),
                    ("$inv", inv.Id));
                if (!isMain && allocs.Any(a => a.PayLocked))
                    throw new InvalidOperationException("Có phiếu Sổ quỹ liên kết với chứng từ này đang khóa sổ. Vui lòng mở khóa phiếu trước.");

                var allocSum = allocs.Sum(a => a.Amt);
                var oldPaidEffective = inv.Status == "PAID" ? inv.Total : allocSum + inv.Offset;
                if (oldPaidEffective <= 0)
                    throw new InvalidOperationException("Chứng từ này hiện có Đã thu/chi = 0 ₫.");

                var nowUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                foreach (var a in allocs)
                {
                    if (isMain)
                        Exec(c, t, "DELETE FROM payment_allocations WHERE id=$aid", ("$aid", a.AllocId));
                    else
                        Exec(c, t, "UPDATE payment_allocations SET deleted_at=$now, deleted_by=$actor WHERE id=$aid",
                            ("$now", nowUtc), ("$actor", effActor > 0 ? effActor : null), ("$aid", a.AllocId));

                    if (!recordPartnerRefundVoucher)
                    {
                        var otherAllocs = N(c, t, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p AND deleted_at IS NULL", ("$p", a.PayId));
                        if (otherAllocs == 0)
                        {
                            if (isMain)
                                Exec(c, t, "DELETE FROM payments WHERE id=$p", ("$p", a.PayId));
                            else
                                Exec(c, t, "UPDATE payments SET deleted_at=$now, deleted_by=$actor, notes=COALESCE(notes,'') || ' [Đã hủy về 0: ' || $reason || ']' WHERE id=$p",
                                    ("$now", nowUtc), ("$actor", effActor > 0 ? effActor : null), ("$reason", cleanReason), ("$p", a.PayId));
                        }
                    }
                }

                string refundVoucherInfo = "";
                var refundTotalToRecord = allocSum + inv.Offset;
                if (recordPartnerRefundVoucher && refundTotalToRecord > 0)
                {
                    var isReceivable = inv.Type is "SALE" or "RENEWAL";
                    var counterDir = isReceivable ? "OUT" : "IN";
                    var counterNo = (counterDir == "IN" ? "PT-" : "PC-") + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                    var catCode = counterDir == "IN" ? "THU_HOAN_NCC" : "CHI_KH_HOAN_TIEN";
                    var catId = N(c, t, "SELECT COALESCE((SELECT id FROM expense_categories WHERE code=$c AND deleted_at IS NULL LIMIT 1), (SELECT id FROM expense_categories WHERE direction=$d AND deleted_at IS NULL ORDER BY id LIMIT 1), 0)",
                        ("$c", catCode), ("$d", counterDir));
                    var counterNote = counterDir == "IN"
                        ? $"Thu hồi / Nhận hoàn lại tiền từ {inv.Partner} ({refundTotalToRecord:N0} ₫ · CT {inv.No}): {cleanReason}"
                        : $"Chi hoàn lại tiền cho {inv.Partner} ({refundTotalToRecord:N0} ₫ · CT {inv.No}): {cleanReason}";

                    Exec(c, t, @"INSERT INTO payments(
                            payment_no,direction,paid_at,method,amount_vnd,notes,
                            expense_category_id,supplier_id,customer_id,v7_order_id,payee_name,reference_doc)
                        VALUES($no,$dir,datetime('now','+7 hours'),$m,$amt,$notes,$cat,$sup,$cust,$ord,$payee,$ref)",
                        ("$no", counterNo), ("$dir", counterDir), ("$m", effMethod), ("$amt", refundTotalToRecord), ("$notes", counterNote),
                        ("$cat", catId > 0 ? catId : null), ("$sup", inv.SupId), ("$cust", inv.CustId), ("$ord", inv.OrdId),
                        ("$payee", inv.Partner), ("$ref", inv.No));
                    refundVoucherInfo = $" và đã ghi phiếu hoàn tiền đối ứng {counterNo} ({refundTotalToRecord:N0} ₫) vào Sổ quỹ {(effMethod == "CASH" ? "Tiền mặt" : "Ngân hàng")}";
                }

                var stamp = VnDateTimeHelper.NowVn.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
                var noteSuffix = $"[Đưa Đã thu/chi về 0 ₫ lúc {stamp}: -{oldPaidEffective:N0} ₫ · Lý do: {cleanReason}]";
                var nextNotes = string.IsNullOrWhiteSpace(inv.Notes) ? noteSuffix : $"{inv.Notes} · {noteSuffix}";
                var nextStatus = inv.Total <= 0 ? "PAID" : "OPEN";

                Exec(c, t, "UPDATE invoices SET offset_vnd=0, status=$st, notes=$notes WHERE id=$id",
                    ("$st", nextStatus), ("$notes", nextNotes), ("$id", inv.Id));

                Log(c, t, "RESET_INVOICE_PAID_ZERO", "INVOICE", inv.Id,
                    $"Đưa Đã thu/chi chứng từ {inv.No} về 0 VND (Trước: {oldPaidEffective:N0} VND → Còn nợ mới: {inv.Total:N0} VND){refundVoucherInfo} · Lý do: {cleanReason}");
                return $"Đã đưa cột Đã thu/chi của chứng từ {inv.No} về 0 ₫ (khôi phục Còn nợ = {inv.Total:N0} ₫){refundVoucherInfo}.";
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    private void RecalculateV7OrderHeaderFromLines(SqliteConnection c, SqliteTransaction t, long orderId)
    {
        if (orderId <= 0) return;
        var lines = QueryTx(c, t, @"SELECT quantity, unit_price_vnd, unit_cost_snapshot_vnd, COALESCE(installer_fee_vnd,0),
                COALESCE(imei,''), COALESCE(plate_no,''), COALESCE(vin_no,'')
            FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL ORDER BY id ASC",
            r => (Qty: L(r, 0), Price: L(r, 1), Cost: L(r, 2), Fee: L(r, 3), Imei: S(r, 4).Trim(), Plate: S(r, 5).Trim(), Vin: S(r, 6).Trim()),
            ("$o", orderId));
        if (lines.Count == 0) return;

        var totalQty = Math.Max(1, lines.Sum(x => x.Qty));
        var totalPrice = lines.Sum(x => x.Qty * x.Price);
        var totalCost = lines.Sum(x => x.Qty * x.Cost);
        var totalFee = lines.Sum(x => x.Qty * x.Fee);
        var imeiSummary = string.Join(", ", lines.Select(x => x.Imei).Where(s => !string.IsNullOrWhiteSpace(s)));
        var plateSummary = string.Join(", ", lines.Select(x => x.Plate).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
        var vinSummary = string.Join(", ", lines.Select(x => x.Vin).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());

        Exec(c, t, @"UPDATE v7_orders
            SET quantity=$q, unit_price_vnd=$p, unit_cost_snapshot_vnd=$cost, installer_fee_vnd=$fee,
                imei=CASE WHEN $im<>'' THEN $im ELSE imei END,
                plate_no=$pl, vin_no=$vn
            WHERE id=$o",
            ("$q", totalQty), ("$p", totalPrice), ("$cost", totalCost), ("$fee", totalFee),
            ("$im", imeiSummary), ("$pl", plateSummary), ("$vn", vinSummary), ("$o", orderId));
    }

    public string UpdateCustomInvoice(long invoiceId, long? customerId, long? supplierId, string partnerLabel, string description, long? productId, long quantity, long unitPriceVnd, string dueAt, string? issuedAt = null)
    {
        if (quantity <= 0 || unitPriceVnd <= 0)
            throw new InvalidOperationException("Số lượng và đơn giá phải lớn hơn 0.");
        if (string.IsNullOrWhiteSpace(description))
            throw new InvalidOperationException("Vui lòng nhập nội dung / diễn giải chứng từ.");

        var total = quantity * unitPriceVnd;
        string issued = VnDateTimeHelper.NowSql();
        if (!string.IsNullOrWhiteSpace(issuedAt))
        {
            if (VnDateTimeHelper.TryParseUserFilterInput(issuedAt, false, out var parsedIssued, out _))
            {
                if (issuedAt.Trim().Length <= 10) parsedIssued = parsedIssued.Date + VnDateTimeHelper.NowVn.TimeOfDay;
                issued = parsedIssued.ToString(VnDateTimeHelper.SqlFormat, CultureInfo.InvariantCulture);
            }
            else issued = issuedAt.Trim();
        }
        var due = string.IsNullOrWhiteSpace(dueAt) ? VnDateTimeHelper.TodayVn.AddDays(15).ToString("yyyy-MM-dd") : dueAt.Trim();
        var noteText = string.IsNullOrWhiteSpace(partnerLabel) ? description.Trim() : $"{partnerLabel.Trim()} — {description.Trim()}";

        return Tx((c, t) =>
        {
            var cur = QueryTx(c, t, "SELECT id, invoice_no, amount_vnd, COALESCE(is_locked,0), COALESCE(v7_order_id,0), COALESCE(renewal_id,0) FROM invoices WHERE id=$id AND deleted_at IS NULL",
                r => (Id: L(r, 0), No: S(r, 1), OldAmt: L(r, 2), Locked: L(r, 3) == 1, OrdId: L(r, 4), RenId: L(r, 5)), ("$id", invoiceId)).SingleOrDefault();
            if (cur.Id == 0) throw new InvalidOperationException("Không tìm thấy chứng từ công nợ.");
            var isMain = IsMainDeveloper(c, t);
            if (cur.Locked && !isMain)
                throw new InvalidOperationException($"Chứng từ {cur.No} đã chốt số, cần mở khóa trước khi chỉnh sửa.");

            if (total != cur.OldAmt)
            {
                if (cur.OrdId > 0)
                {
                    var activeOrdCode = QueryTx(c, t, "SELECT code FROM v7_orders WHERE id=$o AND deleted_at IS NULL AND status='COMPLETED'", r => S(r, 0), ("$o", cur.OrdId)).FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(activeOrdCode))
                        throw new InvalidOperationException($"Chứng từ {cur.No} được liên kết trực tiếp với Đơn hàng {activeOrdCode}. Để đảm bảo đồng nhất Đơn hàng - Kho - Kế toán, vui lòng điều chỉnh giá trên Đơn hàng (hoặc tại Thiết bị) thay vì sửa lệch số tiền riêng ở Kế toán.");
                }
                if (cur.RenId > 0 && N(c, t, "SELECT COUNT(*) FROM renewals WHERE id=$r AND deleted_at IS NULL", ("$r", cur.RenId)) > 0)
                {
                    throw new InvalidOperationException($"Chứng từ {cur.No} được sinh từ đợt gia hạn thiết bị. Để đảm bảo đồng nhất Thiết bị - Đơn hàng - Kế toán, vui lòng sửa số tiền tại mục Lịch sử gia hạn của Thiết bị để hệ thống tự đồng bộ.");
                }
            }

            var paidAmt = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", cur.Id));
            if (total < paidAmt)
                throw new InvalidOperationException($"Tổng tiền chứng từ mới ({total:N0} ₫) không thể nhỏ hơn số tiền đã thanh toán ({paidAmt:N0} ₫).");

            var lineCount = N(c, t, "SELECT COUNT(*) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", cur.Id));
            if (lineCount > 1 && total != cur.OldAmt)
                throw new InvalidOperationException($"Chứng từ {cur.No} gồm {lineCount} dòng sản phẩm gộp. Không thể ghi đè tổng tiền thành 1 dòng đơn lẻ để tránh sai lệch chi tiết hàng hóa.");

            Exec(c, t, @"UPDATE invoices SET
                    customer_id=COALESCE($cust, customer_id),
                    supplier_id=COALESCE($sup, supplier_id),
                    issued_at=$issued,
                    due_at=$due,
                    amount_vnd=$amt,
                    notes=$note
                WHERE id=$id",
                ("$cust", customerId is > 0 ? customerId : null),
                ("$sup", supplierId is > 0 ? supplierId : null),
                ("$issued", issued), ("$due", due), ("$amt", total), ("$note", noteText), ("$id", cur.Id));

            if (lineCount <= 1)
            {
                if (lineCount == 1)
                {
                    Exec(c, t, "UPDATE invoice_lines SET description=$d, product_id=COALESCE($p, product_id), quantity=$q, unit_price_vnd=$u WHERE invoice_id=$i AND deleted_at IS NULL",
                        ("$d", description.Trim()), ("$p", productId is > 0 ? productId : null), ("$q", quantity), ("$u", unitPriceVnd), ("$i", cur.Id));
                }
                else
                {
                    Exec(c, t, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,$q,$u)",
                        ("$i", cur.Id), ("$d", description.Trim()), ("$p", productId is > 0 ? productId : null), ("$q", quantity), ("$u", unitPriceVnd));
                }
            }

            RecalculateInvoiceSettlementStatus(c, t, cur.Id);
            Log(c, t, "UPDATE", "INVOICE", cur.Id, $"Cập nhật chứng từ {cur.No}: {total:N0} VND — {noteText}");
            return $"Đã cập nhật chứng từ công nợ {cur.No} ({total:N0} ₫).";
        });
    }

    public string DeleteInvoice(long invoiceId)
    {
        return Tx((c, t) =>
        {
            var cur = QueryTx(c, t, "SELECT id, invoice_no, amount_vnd, COALESCE(is_locked,0), COALESCE(v7_order_id,0), COALESCE(renewal_id,0) FROM invoices WHERE id=$id AND deleted_at IS NULL",
                r => (Id: L(r, 0), No: S(r, 1), Amt: L(r, 2), Locked: L(r, 3) == 1, OrdId: L(r, 4), RenId: L(r, 5)), ("$id", invoiceId)).SingleOrDefault();
            if (cur.Id == 0) throw new InvalidOperationException("Không tìm thấy chứng từ công nợ.");
            var isMain = IsMainDeveloper(c, t);
            if (cur.Locked && !isMain)
                throw new InvalidOperationException($"Chứng từ {cur.No} đã chốt số, cần mở khóa trước khi xóa.");

            if (cur.OrdId > 0)
            {
                var activeOrdCode = QueryTx(c, t, "SELECT code FROM v7_orders WHERE id=$o AND deleted_at IS NULL AND status='COMPLETED'", r => S(r, 0), ("$o", cur.OrdId)).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(activeOrdCode))
                    throw new InvalidOperationException($"Chứng từ {cur.No} được sinh tự động từ Đơn hàng {activeOrdCode} đang hiệu lực. Để đảm bảo đồng nhất Đơn hàng - Kho - Kế toán, vui lòng Hủy / Xóa mềm trực tiếp tại mục Đơn hàng để hệ thống đồng bộ hoàn kho & hủy công nợ cùng lúc.");
            }
            if (cur.RenId > 0 && N(c, t, "SELECT COUNT(*) FROM renewals WHERE id=$r AND deleted_at IS NULL", ("$r", cur.RenId)) > 0)
            {
                throw new InvalidOperationException($"Chứng từ {cur.No} được sinh tự động từ Đợt gia hạn đang hiệu lực. Vui lòng xóa tại mục Lịch sử gia hạn của Thiết bị (hoặc Đơn gia hạn) để khôi phục hạn thiết bị & hủy công nợ đồng bộ.");
            }

            var payIds = QueryTx(c, t, "SELECT payment_id FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", r => L(r, 0), ("$i", cur.Id));

            if (isMain)
            {
                Exec(c, t, "DELETE FROM payment_allocations WHERE invoice_id=$i", ("$i", cur.Id));
                foreach (var pid in payIds.Distinct())
                {
                    if (N(c, t, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p", ("$p", pid)) == 0)
                        Exec(c, t, "DELETE FROM payments WHERE id=$p", ("$p", pid));
                }
                Exec(c, t, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", cur.Id));
                Exec(c, t, "DELETE FROM invoices WHERE id=$i", ("$i", cur.Id));
                return $"Đã xóa cứng chứng từ công nợ {cur.No} ({cur.Amt:N0} ₫) và các bút toán thanh toán gắn kèm.";
            }
            else
            {
                if (payIds.Count > 0)
                    throw new InvalidOperationException($"Chứng từ {cur.No} đã có phiếu thu/chi phân bổ. Vui lòng xóa phiếu thu/chi bên Sổ quỹ trước khi xóa chứng từ.");
                var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
                Exec(c, t, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                    ("$now", now), ("$actor", ActorId > 0 ? ActorId : null), ("$i", cur.Id));
                Exec(c, t, "UPDATE invoices SET status='VOID', deleted_at=$now, deleted_by=$actor WHERE id=$i",
                    ("$now", now), ("$actor", ActorId > 0 ? ActorId : null), ("$i", cur.Id));
                Log(c, t, "DELETE", "INVOICE", cur.Id, $"Xóa mềm chứng từ công nợ {cur.No} ({cur.Amt:N0} VND)");
                return $"Đã xóa chứng từ công nợ {cur.No} ({cur.Amt:N0} ₫).";
            }
        });
    }

    // =========================================================================
    // QUẢN LÝ TỒN KHO NÂNG CAO: SỬA / XÓA MỀM (CÁC ROLE QUẢN LÝ) & XÓA CỨNG CASCADE / XEM LOG SP (CHỈ ROLE MAIN)
    // =========================================================================

    public bool CanManageInventoryStockUser(long userId)
    {
        if (userId <= 0) return false;
        using var c = Open();
        return CanManageInventoryStock(c, null, userId);
    }

    private bool CanManageInventoryStock(SqliteConnection c, SqliteTransaction? t, long userId)
    {
        if (userId <= 0) return false;
        if (N(c, t, "SELECT COUNT(*) FROM app_users WHERE id=$u AND is_active=1 AND deleted_at IS NULL", ("$u", userId)) == 0)
            return false;
        if (IsMainDeveloper(c, t, userId))
            return true;
        if (N(c, t, "SELECT COUNT(*) FROM app_users WHERE id=$u AND is_owner=1", ("$u", userId)) > 0)
            return true;

        var ovr = QueryAny(c, t, "SELECT COALESCE((SELECT effect FROM user_permission_overrides WHERE user_id=$u AND permission_key=$k AND deleted_at IS NULL LIMIT 1), '')",
            r => S(r, 0), ("$u", userId), ("$k", Permissions.InventoryManageStock)).FirstOrDefault() ?? "";
        if (ovr == "DENY") return false;
        if (ovr == "ALLOW") return true;

        var hasManagerOrAdminRole = N(c, t, @"SELECT COUNT(*)
            FROM user_roles ur
            JOIN roles r ON r.id=ur.role_id
            WHERE ur.user_id=$u AND ur.deleted_at IS NULL AND r.deleted_at IS NULL
              AND UPPER(r.code) IN ('ADMIN','MANAGER')", ("$u", userId)) > 0;
        if (hasManagerOrAdminRole) return true;

        return HasSinglePermissionGrantDb(c, t, userId, Permissions.InventoryManageStock);
    }

    private void RequireManageInventoryStock(SqliteConnection c, SqliteTransaction? t, long actorId)
    {
        if (!CanManageInventoryStock(c, t, actorId))
            throw new InvalidOperationException("Bạn không có quyền quản lý điều chỉnh / xóa mềm tồn kho (yêu cầu các Role Quản lý: Owner, Admin, Quản lý hoặc được cấp quyền).");
    }

    private static void RequireWarehouseAccessForManager(SqliteConnection c, SqliteTransaction? t, long userId, long warehouseId, bool isMainOrOwnerOrAdmin)
    {
        if (warehouseId <= 0 || isMainOrOwnerOrAdmin) return;
        var restricted = N(c, t, "SELECT COUNT(*) FROM user_scope_settings WHERE user_id=$u AND warehouse_mode='SELECTED'", ("$u", userId)) > 0;
        if (!restricted) return;
        var allowed = N(c, t, "SELECT COUNT(*) FROM user_warehouse_scopes WHERE user_id=$u AND warehouse_id=$w", ("$u", userId), ("$w", warehouseId)) > 0;
        if (!allowed)
            throw new InvalidOperationException("Tài khoản của bạn không được phân quyền thao tác trên kho đã chọn.");
    }

    private bool IsMainOrOwnerOrAdmin(SqliteConnection c, SqliteTransaction? t, long userId)
    {
        if (IsMainDeveloper(c, t, userId)) return true;
        return N(c, t, @"SELECT COUNT(*) FROM app_users u
            WHERE u.id=$u AND u.is_active=1 AND (
                u.is_owner=1
                OR EXISTS (SELECT 1 FROM user_roles ur JOIN roles r ON r.id=ur.role_id WHERE ur.user_id=u.id AND ur.deleted_at IS NULL AND UPPER(r.code)='ADMIN')
            )", ("$u", userId)) > 0;
    }

    private static long FindLinkedQuantityPurchaseInvoiceId(SqliteConnection c, SqliteTransaction t, string refType, long refId, long productId, long absQty, string occurredAt)
    {
        if (string.Equals(refType, "PURCHASE_INVOICE", StringComparison.OrdinalIgnoreCase) && refId > 0)
        {
            var exact = N(c, t, "SELECT COALESCE((SELECT id FROM invoices WHERE id=$id AND deleted_at IS NULL AND invoice_type='PURCHASE' LIMIT 1), 0)", ("$id", refId));
            if (exact > 0) return exact;
        }

        if (productId <= 0 || absQty <= 0) return 0;
        return N(c, t, @"SELECT COALESCE((
            SELECT i.id
            FROM invoices i
            JOIN invoice_lines il ON il.invoice_id=i.id AND il.deleted_at IS NULL
            WHERE i.deleted_at IS NULL
              AND i.invoice_type='PURCHASE'
              AND COALESCE(i.v7_order_id,0)=0
              AND COALESCE(i.renewal_id,0)=0
              AND i.invoice_no LIKE 'NK-%'
              AND i.invoice_no NOT LIKE 'NK-NCC%'
              AND il.product_id=$p
              AND il.quantity=$q
              AND ($occ='' OR COALESCE(i.issued_at,'')='' OR ABS(julianday(substr(i.issued_at,1,19)) - julianday(substr($occ,1,19))) <= 2.0)
            ORDER BY CASE WHEN $occ<>'' AND COALESCE(i.issued_at,'')<>'' THEN ABS(julianday(substr(i.issued_at,1,19)) - julianday(substr($occ,1,19))) ELSE 999 END ASC,
                     i.id DESC
            LIMIT 1), 0)",
            ("$p", productId), ("$q", absQty), ("$occ", occurredAt ?? ""));
    }

    public string UpdateQuantityMovement(long movementId, long newWarehouseId, long newLocationId, long newAbsQuantity, string? newNote, long actorId = 0)
    {
        if (movementId <= 0) throw new InvalidOperationException("Không tìm thấy giao dịch số lượng.");
        if (newAbsQuantity <= 0) throw new InvalidOperationException("Số lượng phải lớn hơn 0.");
        if (newWarehouseId <= 0 || newLocationId <= 0) throw new InvalidOperationException("Vui lòng chọn Kho và Vị trí lưu trữ hợp lệ.");

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        ActorId = effActor;
        using var scope = AuditRuntime.As(effActor);
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();
        try
        {
            return Tx((c, t) =>
            {
                RequireManageInventoryStock(c, t, effActor);
                var highPriv = IsMainOrOwnerOrAdmin(c, t, effActor);

                var cur = QueryTx(c, t, @"SELECT q.id, COALESCE(q.document_no,''), q.product_id, q.warehouse_id, q.location_id, q.delta_qty,
                        COALESCE(q.movement_type,''), COALESCE(q.ref_type,''), COALESCE(q.ref_id,0), COALESCE(q.note,''), COALESCE(q.occurred_at,''),
                        COALESCE(p.sku,''), COALESCE(p.name,''), COALESCE(w.name,''), COALESCE(l.name,'')
                    FROM quantity_movements q
                    JOIN products p ON p.id=q.product_id
                    LEFT JOIN warehouses w ON w.id=q.warehouse_id
                    LEFT JOIN warehouse_locations l ON l.id=q.location_id
                    WHERE q.id=$id AND q.deleted_at IS NULL",
                    r => (Id: L(r, 0), Doc: S(r, 1), ProdId: L(r, 2), WhId: L(r, 3), LocId: L(r, 4), Delta: L(r, 5),
                          Type: S(r, 6), RefType: S(r, 7), RefId: L(r, 8), Note: S(r, 9), Occ: S(r, 10),
                          Sku: S(r, 11), ProdName: S(r, 12), OldWhName: S(r, 13), OldLocName: S(r, 14)),
                    ("$id", movementId)).SingleOrDefault();

                if (cur.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy phiếu giao dịch số lượng hoặc phiếu đã bị xóa.");

                RequireWarehouseAccessForManager(c, t, effActor, cur.WhId, highPriv);
                RequireWarehouseAccessForManager(c, t, effActor, newWarehouseId, highPriv);

                var targetLoc = QueryTx(c, t, @"SELECT l.id, w.name, l.name
                    FROM warehouse_locations l
                    JOIN warehouses w ON w.id=l.warehouse_id
                    WHERE l.id=$l AND l.warehouse_id=$w AND l.is_active=1 AND l.deleted_at IS NULL AND w.deleted_at IS NULL",
                    r => (Id: L(r, 0), WhName: S(r, 1), LocName: S(r, 2)),
                    ("$l", newLocationId), ("$w", newWarehouseId)).SingleOrDefault();
                if (targetLoc.Id == 0)
                    throw new InvalidOperationException("Vị trí kho đã chọn không thuộc Kho đích hoặc đã ngừng hoạt động.");

                var oldAbs = Math.Abs(cur.Delta);
                if (cur.RefType is "V7_ORDER" or "V7_ORDER_CANCEL" or "V7_CONSIGN_OUT" or "V7_CONSIGN_RETURN" && cur.RefId > 0)
                {
                    var ord = QueryTx(c, t, "SELECT code, status FROM v7_orders WHERE id=$o AND deleted_at IS NULL",
                        r => (Code: S(r, 0), Status: S(r, 1)), ("$o", cur.RefId)).FirstOrDefault();
                    if (string.Equals(ord.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase) && newAbsQuantity != oldAbs)
                        throw new InvalidOperationException($"Giao dịch này gắn với đơn hàng đã hoàn thành ({ord.Code}), không được thay đổi số lượng xuất/nhập ({oldAbs:N0}). Bạn chỉ được đổi Kho / Vị trí hoặc Ghi chú.");
                }

                var nextDelta = cur.Delta < 0 ? -newAbsQuantity : newAbsQuantity;
                var sameLoc = cur.WhId == newWarehouseId && cur.LocId == newLocationId;
                if (sameLoc)
                {
                    var curBal = N(c, t, "SELECT COALESCE(SUM(delta_qty),0) FROM quantity_movements WHERE product_id=$p AND warehouse_id=$w AND location_id=$l AND deleted_at IS NULL",
                        ("$p", cur.ProdId), ("$w", cur.WhId), ("$l", cur.LocId));
                    var postBal = curBal - cur.Delta + nextDelta;
                    if (postBal < 0)
                        throw new InvalidOperationException($"Không thể chỉnh sửa: Tồn kho tại {cur.OldWhName} / {cur.OldLocName} sẽ bị âm ({postBal:N0}) do hàng đã được xuất cho đơn hàng khác.");
                }
                else
                {
                    var oldBal = N(c, t, "SELECT COALESCE(SUM(delta_qty),0) FROM quantity_movements WHERE product_id=$p AND warehouse_id=$w AND location_id=$l AND deleted_at IS NULL",
                        ("$p", cur.ProdId), ("$w", cur.WhId), ("$l", cur.LocId));
                    var postOldBal = oldBal - cur.Delta;
                    if (postOldBal < 0)
                        throw new InvalidOperationException($"Không thể chuyển phiếu sang kho/vị trí khác: Vị trí cũ ({cur.OldWhName} / {cur.OldLocName}) sẽ bị âm tồn ({postOldBal:N0}) do hàng tại đây đã xuất.");

                    var newBal = N(c, t, "SELECT COALESCE(SUM(delta_qty),0) FROM quantity_movements WHERE product_id=$p AND warehouse_id=$w AND location_id=$l AND deleted_at IS NULL",
                        ("$p", cur.ProdId), ("$w", newWarehouseId), ("$l", newLocationId));
                    var postNewBal = newBal + nextDelta;
                    if (postNewBal < 0)
                        throw new InvalidOperationException($"Kho / Vị trí đích ({targetLoc.WhName} / {targetLoc.LocName}) không đủ tồn khả dụng (hiện có {newBal:N0}, cần xuất {Math.Abs(nextDelta):N0}).");
                }

                var cleanNote = (newNote ?? "").Trim();

                // Đồng bộ công nợ NCC (chứng từ PURCHASE NK-...) nếu đây là phiếu nhập kho RECEIVE và số lượng thay đổi
                string invSyncNote = "";
                if (string.Equals(cur.Type, "RECEIVE", StringComparison.OrdinalIgnoreCase) && newAbsQuantity != oldAbs)
                {
                    var invId = FindLinkedQuantityPurchaseInvoiceId(c, t, cur.RefType, cur.RefId, cur.ProdId, oldAbs, cur.Occ);
                    if (invId > 0)
                    {
                        var inv = QueryTx(c, t, "SELECT invoice_no, COALESCE(is_locked,0) FROM invoices WHERE id=$i AND deleted_at IS NULL",
                            r => (No: S(r, 0), Locked: L(r, 1) == 1), ("$i", invId)).FirstOrDefault();
                        if (inv.Locked && !IsMainDeveloper(c, t, effActor))
                            throw new InvalidOperationException($"Chứng từ công nợ NCC ({inv.No}) gắn với phiếu nhập này đã chốt số. Vui lòng mở chốt số bên Kế toán trước khi sửa số lượng nhập.");

                        var line = QueryTx(c, t, "SELECT id, unit_price_vnd FROM invoice_lines WHERE invoice_id=$i AND product_id=$p AND deleted_at IS NULL ORDER BY CASE WHEN quantity=$q THEN 0 ELSE 1 END, id DESC LIMIT 1",
                            r => (Id: L(r, 0), UnitCost: L(r, 1)), ("$i", invId), ("$p", cur.ProdId), ("$q", oldAbs)).FirstOrDefault();
                        if (line.Id > 0)
                        {
                            Exec(c, t, "UPDATE invoice_lines SET quantity=$nq WHERE id=$lid", ("$nq", newAbsQuantity), ("$lid", line.Id));
                            var nextInvAmt = N(c, t, "SELECT COALESCE(SUM(quantity * unit_price_vnd),0) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId));
                            var paidAmt = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId))
                                + N(c, t, "SELECT COALESCE(offset_vnd,0) FROM invoices WHERE id=$i", ("$i", invId));
                            if (paidAmt > nextInvAmt && !IsMainDeveloper(c, t, effActor))
                                throw new InvalidOperationException($"Chứng từ công nợ NCC ({inv.No}) đã chi {paidAmt:N0} ₫ lớn hơn giá trị mới ({nextInvAmt:N0} ₫). Vui lòng hủy/điều chỉnh phiếu chi trước.");
                            Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", nextInvAmt), ("$i", invId));
                            RecalculateInvoiceSettlementStatus(c, t, invId);
                            Exec(c, t, "UPDATE quantity_movements SET ref_type=COALESCE(NULLIF(ref_type,''),'PURCHASE_INVOICE'), ref_id=COALESCE(ref_id,$inv) WHERE id=$mid",
                                ("$inv", invId), ("$mid", cur.Id));
                            invSyncNote = $" · Đồng bộ công nợ NCC {inv.No} → {nextInvAmt:N0} ₫";
                        }
                    }
                }

                Exec(c, t, @"UPDATE quantity_movements
                    SET warehouse_id=$w, location_id=$l, delta_qty=$d, note=$n
                    WHERE id=$id",
                    ("$w", newWarehouseId), ("$l", newLocationId), ("$d", nextDelta), ("$n", cleanNote), ("$id", cur.Id));

                Log(c, t, "UPDATE_QTY_MOVEMENT", "PRODUCT", cur.ProdId,
                    $"Sửa phiếu {cur.Doc} [{cur.Sku}]: SL {(cur.Delta > 0 ? "+" : "")}{cur.Delta:N0} → {(nextDelta > 0 ? "+" : "")}{nextDelta:N0}, Vị trí {cur.OldWhName}/{cur.OldLocName} → {targetLoc.WhName}/{targetLoc.LocName}{invSyncNote}");

                return $"Đã cập nhật giao dịch {cur.Doc}: {(nextDelta > 0 ? "+" : "")}{nextDelta:N0} tại {targetLoc.WhName} / {targetLoc.LocName}{invSyncNote}.";
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public string AdjustQuantityLocationBalance(long productId, long currentWarehouseId, long currentLocationId, long targetWarehouseId, long targetLocationId, long newQuantity, string? reasonNote, long actorId = 0)
    {
        if (productId <= 0) throw new InvalidOperationException("Không tìm thấy sản phẩm.");
        if (newQuantity < 0) throw new InvalidOperationException("Số lượng tồn kho thực tế không được âm.");
        if (targetWarehouseId <= 0 || targetLocationId <= 0) throw new InvalidOperationException("Vui lòng chọn Kho và Vị trí đích hợp lệ.");

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        ActorId = effActor;
        using var scope = AuditRuntime.As(effActor);
        try
        {
            return Tx((c, t) =>
            {
                RequireManageInventoryStock(c, t, effActor);
                var highPriv = IsMainOrOwnerOrAdmin(c, t, effActor);
                if (currentWarehouseId > 0) RequireWarehouseAccessForManager(c, t, effActor, currentWarehouseId, highPriv);
                RequireWarehouseAccessForManager(c, t, effActor, targetWarehouseId, highPriv);

                var prod = QueryTx(c, t, "SELECT id, sku, name, is_serialized FROM products WHERE id=$id AND deleted_at IS NULL",
                    r => (Id: L(r, 0), Sku: S(r, 1), Name: S(r, 2), IsImei: L(r, 3) == 1), ("$id", productId)).SingleOrDefault();
                if (prod.Id == 0 || prod.IsImei)
                    throw new InvalidOperationException("Chỉ áp dụng điều chỉnh vị trí/số lượng cho sản phẩm quản lý theo số lượng.");

                var targetLoc = QueryTx(c, t, @"SELECT l.id, w.name, l.name
                    FROM warehouse_locations l
                    JOIN warehouses w ON w.id=l.warehouse_id
                    WHERE l.id=$l AND l.warehouse_id=$w AND l.is_active=1 AND l.deleted_at IS NULL AND w.deleted_at IS NULL",
                    r => (Id: L(r, 0), WhName: S(r, 1), LocName: S(r, 2)),
                    ("$l", targetLocationId), ("$w", targetWarehouseId)).SingleOrDefault();
                if (targetLoc.Id == 0)
                    throw new InvalidOperationException("Vị trí lưu trữ đích không hợp lệ.");

                var cleanReason = string.IsNullOrWhiteSpace(reasonNote) ? "Điều chỉnh quản lý kho" : reasonNote.Trim();
                var curBal = (currentWarehouseId > 0 && currentLocationId > 0)
                    ? N(c, t, "SELECT COALESCE(SUM(delta_qty),0) FROM quantity_movements WHERE product_id=$p AND warehouse_id=$w AND location_id=$l AND deleted_at IS NULL",
                        ("$p", productId), ("$w", currentWarehouseId), ("$l", currentLocationId))
                    : 0;

                var movedLoc = currentWarehouseId > 0 && currentLocationId > 0 && (currentWarehouseId != targetWarehouseId || currentLocationId != targetLocationId);
                if (movedLoc && curBal > 0)
                {
                    Exec(c, t, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,note,actor_user_id)
                        VALUES('Q-'||lower(hex(randomblob(8))),$p,$w,$l,$d,'TRANSFER_OUT',$n,$u)",
                        ("$p", productId), ("$w", currentWarehouseId), ("$l", currentLocationId), ("$d", -curBal),
                        ("$n", $"Chuyển vị trí sang {targetLoc.WhName}/{targetLoc.LocName}: {cleanReason}"), ("$u", effActor));
                    Exec(c, t, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,note,actor_user_id)
                        VALUES('Q-'||lower(hex(randomblob(8))),$p,$w,$l,$d,'TRANSFER_IN',$n,$u)",
                        ("$p", productId), ("$w", targetWarehouseId), ("$l", targetLocationId), ("$d", curBal),
                        ("$n", $"Nhận chuyển vị trí: {cleanReason}"), ("$u", effActor));
                }

                var baseAtTarget = movedLoc
                    ? Math.Max(0, curBal)
                    : N(c, t, "SELECT COALESCE(SUM(delta_qty),0) FROM quantity_movements WHERE product_id=$p AND warehouse_id=$w AND location_id=$l AND deleted_at IS NULL",
                        ("$p", productId), ("$w", targetWarehouseId), ("$l", targetLocationId));

                var diff = movedLoc
                    ? (newQuantity - Math.Max(0, curBal))
                    : (newQuantity - baseAtTarget);

                if (diff != 0)
                {
                    var afterTarget = N(c, t, "SELECT COALESCE(SUM(delta_qty),0) FROM quantity_movements WHERE product_id=$p AND warehouse_id=$w AND location_id=$l AND deleted_at IS NULL",
                        ("$p", productId), ("$w", targetWarehouseId), ("$l", targetLocationId)) + diff;
                    if (afterTarget < 0)
                        throw new InvalidOperationException("Số lượng sau điều chỉnh không hợp lệ (tồn vị trí bị âm).");

                    Exec(c, t, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,note,actor_user_id)
                        VALUES('Q-'||lower(hex(randomblob(8))),$p,$w,$l,$d,'ADJUST',$n,$u)",
                        ("$p", productId), ("$w", targetWarehouseId), ("$l", targetLocationId), ("$d", diff),
                        ("$n", $"Điều chỉnh tồn kho ({(diff > 0 ? "+" : "")}{diff:N0}): {cleanReason}"), ("$u", effActor));
                }

                if (!movedLoc && diff == 0)
                    return "Số lượng và vị trí kho không thay đổi.";

                Log(c, t, "ADJUST_QTY_LOCATION", "PRODUCT", productId,
                    $"Điều chỉnh tồn/vị trí [{prod.Sku}]: {curBal:N0} → {newQuantity:N0} tại {targetLoc.WhName}/{targetLoc.LocName} ({cleanReason})");

                return $"Đã cập nhật tồn kho [{prod.Sku}] → {newQuantity:N0} tại {targetLoc.WhName} / {targetLoc.LocName}.";
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public string UpdateImeiStockUnit(long stockUnitId, string newImei, long? newWarehouseId, string? newNotes, long actorId = 0)
    {
        var cleanImei = (newImei ?? "").Trim();
        if (stockUnitId <= 0) throw new InvalidOperationException("Không tìm thấy thiết bị IMEI.");
        if (string.IsNullOrWhiteSpace(cleanImei) || cleanImei.Length > 64)
            throw new InvalidOperationException("Số IMEI không được để trống và tối đa 64 ký tự.");

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        ActorId = effActor;
        using var scope = AuditRuntime.As(effActor);
        try
        {
            return Tx((c, t) =>
            {
                RequireManageInventoryStock(c, t, effActor);
                var highPriv = IsMainOrOwnerOrAdmin(c, t, effActor);

                var cur = QueryTx(c, t, @"SELECT u.id, u.product_id, u.imei, u.status, COALESCE(u.warehouse_id,0), COALESCE(u.notes,''), COALESCE(p.sku,''), COALESCE(w.name,'')
                    FROM stock_units u
                    JOIN products p ON p.id=u.product_id
                    LEFT JOIN warehouses w ON w.id=u.warehouse_id
                    WHERE u.id=$id AND u.deleted_at IS NULL",
                    r => (Id: L(r, 0), ProdId: L(r, 1), Imei: S(r, 2), Status: S(r, 3), WhId: L(r, 4), Notes: S(r, 5), Sku: S(r, 6), WhName: S(r, 7)),
                    ("$id", stockUnitId)).SingleOrDefault();

                if (cur.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy thiết bị IMEI hoặc đã bị xóa.");

                if (cur.WhId > 0)
                    RequireWarehouseAccessForManager(c, t, effActor, cur.WhId, highPriv);

                if (!string.Equals(cleanImei, cur.Imei, StringComparison.OrdinalIgnoreCase))
                {
                    var dup = N(c, t, "SELECT COUNT(*) FROM stock_units WHERE id<>$id AND deleted_at IS NULL AND LOWER(TRIM(imei))=LOWER($im)",
                        ("$id", cur.Id), ("$im", cleanImei));
                    if (dup > 0)
                        throw new InvalidOperationException($"Số IMEI '{cleanImei}' đã tồn tại trên một thiết bị khác trong hệ thống.");
                }

                long? targetWh = cur.WhId > 0 ? cur.WhId : null;
                string targetWhName = cur.WhName;
                if (cur.Status == "IN_STOCK" && newWarehouseId is > 0 && newWarehouseId.Value != cur.WhId)
                {
                    RequireWarehouseAccessForManager(c, t, effActor, newWarehouseId.Value, highPriv);
                    targetWhName = QueryTx(c, t, "SELECT name FROM warehouses WHERE id=$w AND deleted_at IS NULL", r => S(r, 0), ("$w", newWarehouseId.Value)).SingleOrDefault() ?? "";
                    if (string.IsNullOrWhiteSpace(targetWhName))
                        throw new InvalidOperationException("Kho lưu trữ đã chọn không tồn tại.");
                    targetWh = newWarehouseId.Value;
                }

                var cleanNotes = (newNotes ?? "").Trim();
                Exec(c, t, @"UPDATE stock_units
                    SET imei=$im, warehouse_id=$w, notes=$n, updated_at=strftime('%Y-%m-%dT%H:%M:%fZ','now'), updated_by=$actor
                    WHERE id=$id",
                    ("$im", cleanImei), ("$w", targetWh), ("$n", cleanNotes), ("$actor", effActor), ("$id", cur.Id));

                if (!string.Equals(cleanImei, cur.Imei, StringComparison.OrdinalIgnoreCase))
                {
                    using (AuditRuntime.AllowCompletedOrderSync())
                    {
                        var affectedOrders = QueryTx(c, t, @"SELECT DISTINCT order_id FROM v7_order_lines
                            WHERE deleted_at IS NULL AND (stock_unit_id=$s OR LOWER(TRIM(COALESCE(imei,'')))=LOWER($oldIm))",
                            r => L(r, 0), ("$s", cur.Id), ("$oldIm", cur.Imei));
                        Exec(c, t, @"UPDATE v7_order_lines SET imei=$newIm
                            WHERE deleted_at IS NULL AND (stock_unit_id=$s OR LOWER(TRIM(COALESCE(imei,'')))=LOWER($oldIm))",
                            ("$newIm", cleanImei), ("$s", cur.Id), ("$oldIm", cur.Imei));
                        foreach (var ordId in affectedOrders)
                            RecalculateV7OrderHeaderFromLines(c, t, ordId);
                    }
                }

                Log(c, t, "UPDATE_IMEI_STOCK", "PRODUCT", cur.ProdId,
                    $"Sửa IMEI [{cur.Sku}]: {cur.Imei} → {cleanImei}, Kho: {cur.WhName} → {targetWhName}");

                return $"Đã cập nhật thiết bị IMEI {cleanImei}{(cur.Status == "IN_STOCK" && !string.IsNullOrWhiteSpace(targetWhName) ? $" (Kho: {targetWhName})" : "")}.";
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public string SoftDeleteQuantityMovement(long movementId, long actorId = 0)
    {
        if (movementId <= 0) throw new InvalidOperationException("Không tìm thấy giao dịch số lượng.");

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        ActorId = effActor;
        using var scope = AuditRuntime.As(effActor);
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();
        try
        {
            return Tx((c, t) =>
            {
                RequireManageInventoryStock(c, t, effActor);
                var highPriv = IsMainOrOwnerOrAdmin(c, t, effActor);

                var cur = QueryTx(c, t, @"SELECT q.id, COALESCE(q.document_no,''), q.product_id, q.warehouse_id, q.location_id, q.delta_qty,
                        COALESCE(q.movement_type,''), COALESCE(q.ref_type,''), COALESCE(q.ref_id,0), COALESCE(q.occurred_at,''),
                        COALESCE(p.sku,''), COALESCE(w.name,''), COALESCE(l.name,'')
                    FROM quantity_movements q
                    JOIN products p ON p.id=q.product_id
                    LEFT JOIN warehouses w ON w.id=q.warehouse_id
                    LEFT JOIN warehouse_locations l ON l.id=q.location_id
                    WHERE q.id=$id AND q.deleted_at IS NULL",
                    r => (Id: L(r, 0), Doc: S(r, 1), ProdId: L(r, 2), WhId: L(r, 3), LocId: L(r, 4), Delta: L(r, 5),
                          Type: S(r, 6), RefType: S(r, 7), RefId: L(r, 8), Occ: S(r, 9),
                          Sku: S(r, 10), WhName: S(r, 11), LocName: S(r, 12)),
                    ("$id", movementId)).SingleOrDefault();

                if (cur.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy phiếu giao dịch số lượng hoặc phiếu đã được xóa.");

                RequireWarehouseAccessForManager(c, t, effActor, cur.WhId, highPriv);

                // Ràng buộc 1: Không cho phép xóa mềm nếu giao dịch gắn với Đơn hàng đã hoàn thành
                if (cur.RefType is "V7_ORDER" or "V7_ORDER_CANCEL" or "V7_CONSIGN_OUT" or "V7_CONSIGN_RETURN" && cur.RefId > 0)
                {
                    var ord = QueryTx(c, t, "SELECT code, status FROM v7_orders WHERE id=$o AND deleted_at IS NULL",
                        r => (Code: S(r, 0), Status: S(r, 1)), ("$o", cur.RefId)).FirstOrDefault();
                    if (string.Equals(ord.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Không thể xóa mềm: Giao dịch {cur.Doc} gắn với Đơn hàng đã hoàn thành ({ord.Code}). Quy tắc bảo toàn dữ liệu không cho phép xóa khi có đơn hoàn thành.");
                    if (!string.IsNullOrWhiteSpace(ord.Code) && !string.Equals(ord.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Giao dịch {cur.Doc} đang gắn với Đơn hàng {ord.Code} ({ord.Status}). Vui lòng hủy đơn hàng trước khi xóa phiếu kho.");
                }

                // Ràng buộc 2: Nếu xóa phiếu dương (+RECEIVE / +TRANSFER_IN / +ADJUST) làm âm tồn kho vị trí (do đã xuất cho đơn hàng hoàn thành) -> chặn!
                if (cur.Delta > 0)
                {
                    var curLocBal = N(c, t, "SELECT COALESCE(SUM(delta_qty),0) FROM quantity_movements WHERE product_id=$p AND warehouse_id=$w AND location_id=$l AND deleted_at IS NULL",
                        ("$p", cur.ProdId), ("$w", cur.WhId), ("$l", cur.LocId));
                    var postBal = curLocBal - cur.Delta;
                    if (postBal < 0)
                        throw new InvalidOperationException($"Không thể xóa mềm phiếu {cur.Doc} (+{cur.Delta:N0}): Một phần hoặc toàn bộ lô hàng này đã được xuất cho đơn hàng, nếu xóa tồn kho tại {cur.WhName}/{cur.LocName} sẽ bị âm ({postBal:N0}).");
                }

                var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
                string invMsg = "";

                if (string.Equals(cur.Type, "RECEIVE", StringComparison.OrdinalIgnoreCase) && cur.Delta > 0)
                {
                    var invId = FindLinkedQuantityPurchaseInvoiceId(c, t, cur.RefType, cur.RefId, cur.ProdId, Math.Abs(cur.Delta), cur.Occ);
                    if (invId > 0)
                    {
                        var inv = QueryTx(c, t, "SELECT invoice_no, COALESCE(is_locked,0) FROM invoices WHERE id=$i AND deleted_at IS NULL",
                            r => (No: S(r, 0), Locked: L(r, 1) == 1), ("$i", invId)).FirstOrDefault();
                        if (inv.Locked)
                            throw new InvalidOperationException($"Chứng từ công nợ NCC ({inv.No}) của phiếu nhập này đã chốt số, không thể xóa mềm.");
                        var paidAmt = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId))
                            + N(c, t, "SELECT COALESCE(offset_vnd,0) FROM invoices WHERE id=$i", ("$i", invId));
                        if (paidAmt > 0)
                            throw new InvalidOperationException($"Chứng từ công nợ NCC ({inv.No}) của phiếu nhập này đã chi {paidAmt:N0} ₫. Vui lòng hủy thu/chi bên Kế toán trước khi xóa mềm phiếu nhập.");

                        Exec(c, t, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND product_id=$p AND deleted_at IS NULL",
                            ("$now", now), ("$actor", effActor), ("$i", invId), ("$p", cur.ProdId));
                        var remLines = N(c, t, "SELECT COUNT(*) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId));
                        if (remLines == 0)
                        {
                            Exec(c, t, "UPDATE invoices SET status='VOID', deleted_at=$now, deleted_by=$actor WHERE id=$i",
                                ("$now", now), ("$actor", effActor), ("$i", invId));
                            invMsg = $" · Đã hủy chứng từ công nợ NCC {inv.No}";
                        }
                        else
                        {
                            var nextAmt = N(c, t, "SELECT COALESCE(SUM(quantity * unit_price_vnd),0) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId));
                            Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", nextAmt), ("$i", invId));
                            RecalculateInvoiceSettlementStatus(c, t, invId);
                            invMsg = $" · Đã cập nhật chứng từ NCC {inv.No} → {nextAmt:N0} ₫";
                        }
                    }
                }

                Exec(c, t, "UPDATE quantity_movements SET deleted_at=$now, deleted_by=$actor WHERE id=$id AND deleted_at IS NULL",
                    ("$now", now), ("$actor", effActor), ("$id", cur.Id));

                Log(c, t, "SOFT_DELETE_QTY_MOVEMENT", "PRODUCT", cur.ProdId,
                    $"Xóa mềm phiếu kho {cur.Doc} [{cur.Sku}] ({(cur.Delta > 0 ? "+" : "")}{cur.Delta:N0} tại {cur.WhName}/{cur.LocName}){invMsg}");

                return $"Đã xóa mềm phiếu giao dịch {cur.Doc}{invMsg}.";
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public string SoftDeleteImeiStockUnit(long stockUnitId, long actorId = 0)
    {
        if (stockUnitId <= 0) throw new InvalidOperationException("Không tìm thấy thiết bị IMEI.");

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        ActorId = effActor;
        using var scope = AuditRuntime.As(effActor);
        try
        {
            return Tx((c, t) =>
            {
                RequireManageInventoryStock(c, t, effActor);
                var highPriv = IsMainOrOwnerOrAdmin(c, t, effActor);

                var cur = QueryTx(c, t, @"SELECT u.id, u.product_id, u.imei, u.status, COALESCE(u.warehouse_id,0), COALESCE(p.sku,'')
                    FROM stock_units u
                    JOIN products p ON p.id=u.product_id
                    WHERE u.id=$id AND u.deleted_at IS NULL",
                    r => (Id: L(r, 0), ProdId: L(r, 1), Imei: S(r, 2), Status: S(r, 3), WhId: L(r, 4), Sku: S(r, 5)),
                    ("$id", stockUnitId)).SingleOrDefault();

                if (cur.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy thiết bị IMEI hoặc thiết bị đã bị xóa.");

                if (cur.WhId > 0)
                    RequireWarehouseAccessForManager(c, t, effActor, cur.WhId, highPriv);

                var compOrderCode = QueryTx(c, t, @"SELECT o.code
                    FROM v7_order_lines l
                    JOIN v7_orders o ON o.id=l.order_id
                    WHERE l.deleted_at IS NULL AND o.deleted_at IS NULL AND o.status='COMPLETED'
                      AND (l.stock_unit_id=$s OR LOWER(TRIM(COALESCE(l.imei,'')))=LOWER($im))
                    ORDER BY o.id DESC LIMIT 1",
                    r => S(r, 0), ("$s", cur.Id), ("$im", cur.Imei)).FirstOrDefault() ?? "";

                var hasAct = N(c, t, "SELECT COUNT(*) FROM activations WHERE stock_unit_id=$s AND deleted_at IS NULL", ("$s", cur.Id)) > 0;
                if (cur.Status == "INSTALLED" || hasAct || !string.IsNullOrWhiteSpace(compOrderCode))
                {
                    var ordPart = !string.IsNullOrWhiteSpace(compOrderCode) ? $" (Đơn hoàn thành: {compOrderCode})" : "";
                    throw new InvalidOperationException($"Không thể xóa mềm: Thiết bị IMEI {cur.Imei} đã phát sinh đơn hàng hoàn thành / đã kích hoạt lắp đặt{ordPart}.");
                }

                if (cur.Status is "CONSIGNED" or "TECHNICIAN")
                    throw new InvalidOperationException($"Thiết bị IMEI {cur.Imei} đang ở trạng thái Ký gửi / Kỹ thuật giữ. Vui lòng thu hồi về kho trước khi xóa mềm.");

                var activeOrderCode = QueryTx(c, t, @"SELECT o.code
                    FROM v7_order_lines l
                    JOIN v7_orders o ON o.id=l.order_id
                    WHERE l.deleted_at IS NULL AND o.deleted_at IS NULL AND o.status<>'CANCELLED'
                      AND (l.stock_unit_id=$s OR LOWER(TRIM(COALESCE(l.imei,'')))=LOWER($im))
                    ORDER BY o.id DESC LIMIT 1",
                    r => S(r, 0), ("$s", cur.Id), ("$im", cur.Imei)).FirstOrDefault() ?? "";
                if (!string.IsNullOrWhiteSpace(activeOrderCode))
                    throw new InvalidOperationException($"Thiết bị IMEI {cur.Imei} đang gắn với đơn hàng {activeOrderCode}. Vui lòng hủy / gỡ khỏi đơn trước khi xóa mềm.");

                var recvTx = QueryTx(c, t, @"SELECT tx.id, tx.code, COALESCE(tl.unit_cost_snapshot_vnd,0)
                    FROM inventory_transaction_lines tl
                    JOIN inventory_transactions tx ON tx.id=tl.transaction_id
                    WHERE tl.stock_unit_id=$s AND tl.deleted_at IS NULL AND tx.deleted_at IS NULL AND tx.movement_type='RECEIVE'
                    ORDER BY tl.id DESC LIMIT 1",
                    r => (TxId: L(r, 0), Code: S(r, 1), Cost: L(r, 2)), ("$s", cur.Id)).FirstOrDefault();

                var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
                string invMsg = "";
                if (recvTx.TxId > 0 && !string.IsNullOrWhiteSpace(recvTx.Code))
                {
                    var inv = QueryTx(c, t, @"SELECT id, invoice_no, amount_vnd, COALESCE(is_locked,0)
                        FROM invoices
                        WHERE deleted_at IS NULL AND invoice_type='PURCHASE'
                          AND (notes LIKE '%(' || $code || ')%' OR EXISTS (SELECT 1 FROM invoice_lines il WHERE il.invoice_id=invoices.id AND il.deleted_at IS NULL AND il.description LIKE '%(' || $code || ')%'))
                        ORDER BY id DESC LIMIT 1",
                        r => (Id: L(r, 0), No: S(r, 1), Amt: L(r, 2), Locked: L(r, 3) == 1),
                        ("$code", recvTx.Code)).FirstOrDefault();
                    if (inv.Id > 0)
                    {
                        if (inv.Locked)
                            throw new InvalidOperationException($"Chứng từ công nợ NCC ({inv.No}) của lô nhập {recvTx.Code} đã chốt số, không thể xóa mềm IMEI này.");
                        var paidAmt = N(c, t, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", inv.Id))
                            + N(c, t, "SELECT COALESCE(offset_vnd,0) FROM invoices WHERE id=$i", ("$i", inv.Id));
                        var line = QueryTx(c, t, "SELECT id, quantity, unit_price_vnd FROM invoice_lines WHERE invoice_id=$i AND product_id=$p AND deleted_at IS NULL ORDER BY id DESC LIMIT 1",
                            r => (Id: L(r, 0), Qty: L(r, 1), Price: L(r, 2)), ("$i", inv.Id), ("$p", cur.ProdId)).FirstOrDefault();
                        if (line.Id > 0)
                        {
                            var deduct = line.Price > 0 ? line.Price : recvTx.Cost;
                            var nextInvAmt = Math.Max(0, inv.Amt - deduct);
                            if (paidAmt > nextInvAmt)
                                throw new InvalidOperationException($"Chứng từ công nợ NCC ({inv.No}) đã chi {paidAmt:N0} ₫ lớn hơn công nợ còn lại ({nextInvAmt:N0} ₫). Vui lòng hủy thu/chi bên Kế toán trước.");
                            if (line.Qty <= 1 && nextInvAmt == 0)
                            {
                                Exec(c, t, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                                    ("$now", now), ("$actor", effActor), ("$i", inv.Id));
                                Exec(c, t, "UPDATE invoices SET status='VOID', deleted_at=$now, deleted_by=$actor WHERE id=$i",
                                    ("$now", now), ("$actor", effActor), ("$i", inv.Id));
                                invMsg = $" · Đã hủy chứng từ công nợ NCC {inv.No}";
                            }
                            else
                            {
                                if (line.Qty > 1)
                                    Exec(c, t, "UPDATE invoice_lines SET quantity=quantity-1 WHERE id=$lid", ("$lid", line.Id));
                                else
                                    Exec(c, t, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE id=$lid", ("$now", now), ("$actor", effActor), ("$lid", line.Id));
                                Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", nextInvAmt), ("$i", inv.Id));
                                RecalculateInvoiceSettlementStatus(c, t, inv.Id);
                                invMsg = $" · Đã giảm công nợ NCC {inv.No} còn {nextInvAmt:N0} ₫";
                            }
                        }
                    }
                }

                var affectedTxIds = QueryTx(c, t, "SELECT DISTINCT transaction_id FROM inventory_transaction_lines WHERE stock_unit_id=$s AND deleted_at IS NULL",
                    r => L(r, 0), ("$s", cur.Id));
                Exec(c, t, "UPDATE inventory_transaction_lines SET deleted_at=$now, deleted_by=$actor WHERE stock_unit_id=$s AND deleted_at IS NULL",
                    ("$now", now), ("$actor", effActor), ("$s", cur.Id));
                foreach (var txId in affectedTxIds)
                {
                    if (N(c, t, "SELECT COUNT(*) FROM inventory_transaction_lines WHERE transaction_id=$t AND deleted_at IS NULL", ("$t", txId)) == 0)
                        Exec(c, t, "UPDATE inventory_transactions SET deleted_at=$now, deleted_by=$actor WHERE id=$t AND deleted_at IS NULL",
                            ("$now", now), ("$actor", effActor), ("$t", txId));
                }

                var archivedImei = $"{cur.Imei}#DEL#{cur.Id}";
                Exec(c, t, "UPDATE stock_units SET imei=$im, deleted_at=$now, deleted_by=$actor, updated_at=$now, updated_by=$actor WHERE id=$id",
                    ("$im", archivedImei), ("$now", now), ("$actor", effActor), ("$id", cur.Id));

                Log(c, t, "SOFT_DELETE_IMEI_STOCK", "PRODUCT", cur.ProdId,
                    $"Xóa mềm IMEI {cur.Imei} [{cur.Sku}]{invMsg}");

                return $"Đã xóa mềm thiết bị IMEI {cur.Imei}{invMsg}.";
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public string SoftDeleteProductFromInventory(long productId, long actorId = 0)
    {
        if (productId <= 0) throw new InvalidOperationException("Không tìm thấy sản phẩm.");

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        ActorId = effActor;
        using var scope = AuditRuntime.As(effActor);
        try
        {
            return Tx((c, t) =>
            {
                RequireManageInventoryStock(c, t, effActor);

                var prod = QueryTx(c, t, "SELECT id, sku, name FROM products WHERE id=$id AND deleted_at IS NULL",
                    r => (Id: L(r, 0), Sku: S(r, 1), Name: S(r, 2)), ("$id", productId)).SingleOrDefault();
                if (prod.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy sản phẩm hoặc sản phẩm đã được xóa.");

                var completedCodes = QueryTx(c, t, @"SELECT DISTINCT o.code
                    FROM v7_orders o
                    LEFT JOIN v7_order_lines l ON l.order_id=o.id AND l.deleted_at IS NULL
                    WHERE o.deleted_at IS NULL AND o.status='COMPLETED' AND (o.product_id=$p OR l.product_id=$p)
                    ORDER BY o.id DESC LIMIT 10",
                    r => S(r, 0), ("$p", productId));
                if (completedCodes.Count > 0)
                {
                    var totalComp = N(c, t, @"SELECT COUNT(DISTINCT o.id)
                        FROM v7_orders o
                        LEFT JOIN v7_order_lines l ON l.order_id=o.id AND l.deleted_at IS NULL
                        WHERE o.deleted_at IS NULL AND o.status='COMPLETED' AND (o.product_id=$p OR l.product_id=$p)", ("$p", productId));
                    throw new InvalidOperationException($"Không thể xóa mềm sản phẩm [{prod.Sku}] {prod.Name}: Sản phẩm đã có {totalComp} đơn hàng ĐÃ HOÀN THÀNH ({string.Join(", ", completedCodes.Take(5))}{(totalComp > 5 ? "..." : "")}).");
                }

                var activeActCount = N(c, t, "SELECT COUNT(*) FROM activations WHERE product_id=$p AND deleted_at IS NULL", ("$p", productId));
                if (activeActCount > 0)
                    throw new InvalidOperationException($"Không thể xóa mềm sản phẩm [{prod.Sku}]: Đang có {activeActCount} thiết bị đã kích hoạt hiệu lực.");

                var openOrders = QueryTx(c, t, @"SELECT DISTINCT o.code
                    FROM v7_orders o
                    LEFT JOIN v7_order_lines l ON l.order_id=o.id AND l.deleted_at IS NULL
                    WHERE o.deleted_at IS NULL AND o.status NOT IN ('COMPLETED','CANCELLED') AND (o.product_id=$p OR l.product_id=$p)
                    ORDER BY o.id DESC LIMIT 5",
                    r => S(r, 0), ("$p", productId));
                if (openOrders.Count > 0)
                    throw new InvalidOperationException($"Sản phẩm [{prod.Sku}] đang nằm trong đơn hàng đang xử lý ({string.Join(", ", openOrders)}). Vui lòng hủy đơn hàng trước khi xóa mềm sản phẩm.");

                // Kiểm tra công nợ NCC gắn với sản phẩm chưa thanh toán/chưa chốt số
                var lockedOrPaidInv = QueryTx(c, t, @"SELECT i.invoice_no
                    FROM invoices i
                    JOIN invoice_lines il ON il.invoice_id=i.id AND il.deleted_at IS NULL
                    WHERE i.deleted_at IS NULL AND il.product_id=$p
                      AND (COALESCE(i.is_locked,0)=1
                           OR COALESCE(i.offset_vnd,0)>0
                           OR EXISTS (SELECT 1 FROM payment_allocations pa WHERE pa.invoice_id=i.id AND pa.deleted_at IS NULL))
                    LIMIT 3",
                    r => S(r, 0), ("$p", productId));
                if (lockedOrPaidInv.Count > 0)
                    throw new InvalidOperationException($"Sản phẩm [{prod.Sku}] đang gắn với chứng từ công nợ đã chốt số hoặc đã thanh toán ({string.Join(", ", lockedOrPaidInv)}). Không thể xóa mềm.");

                var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

                // Dọn mềm chứng từ PURCHASE chưa thanh toán của riêng sản phẩm này
                var openInvIds = QueryTx(c, t, @"SELECT DISTINCT i.id
                    FROM invoices i
                    JOIN invoice_lines il ON il.invoice_id=i.id AND il.deleted_at IS NULL
                    WHERE i.deleted_at IS NULL AND il.product_id=$p",
                    r => L(r, 0), ("$p", productId));
                foreach (var invId in openInvIds)
                {
                    Exec(c, t, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND product_id=$p AND deleted_at IS NULL",
                        ("$now", now), ("$actor", effActor), ("$i", invId), ("$p", productId));
                    if (N(c, t, "SELECT COUNT(*) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId)) == 0)
                        Exec(c, t, "UPDATE invoices SET status='VOID', deleted_at=$now, deleted_by=$actor WHERE id=$i",
                            ("$now", now), ("$actor", effActor), ("$i", invId));
                    else
                    {
                        var nextAmt = N(c, t, "SELECT COALESCE(SUM(quantity * unit_price_vnd),0) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId));
                        Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", nextAmt), ("$i", invId));
                        RecalculateInvoiceSettlementStatus(c, t, invId);
                    }
                }

                // Dọn mềm tồn kho IMEI, phiếu nhập IMEI và sổ số lượng
                var txIds = QueryTx(c, t, "SELECT DISTINCT transaction_id FROM inventory_transaction_lines WHERE product_id=$p AND deleted_at IS NULL",
                    r => L(r, 0), ("$p", productId));
                Exec(c, t, "UPDATE inventory_transaction_lines SET deleted_at=$now, deleted_by=$actor WHERE product_id=$p AND deleted_at IS NULL",
                    ("$now", now), ("$actor", effActor), ("$p", productId));
                foreach (var txId in txIds)
                {
                    if (N(c, t, "SELECT COUNT(*) FROM inventory_transaction_lines WHERE transaction_id=$t AND deleted_at IS NULL", ("$t", txId)) == 0)
                        Exec(c, t, "UPDATE inventory_transactions SET deleted_at=$now, deleted_by=$actor WHERE id=$t AND deleted_at IS NULL",
                            ("$now", now), ("$actor", effActor), ("$t", txId));
                }

                Exec(c, t, "UPDATE stock_units SET imei=imei||'#DEL#'||id, deleted_at=$now, deleted_by=$actor WHERE product_id=$p AND deleted_at IS NULL",
                    ("$now", now), ("$actor", effActor), ("$p", productId));
                Exec(c, t, "UPDATE quantity_movements SET deleted_at=$now, deleted_by=$actor WHERE product_id=$p AND deleted_at IS NULL",
                    ("$now", now), ("$actor", effActor), ("$p", productId));
                Exec(c, t, "UPDATE products SET is_active=0, deleted_at=$now, deleted_by=$actor WHERE id=$p AND deleted_at IS NULL",
                    ("$now", now), ("$actor", effActor), ("$p", productId));

                Log(c, t, "SOFT_DELETE_PRODUCT", "PRODUCT", productId,
                    $"Xóa mềm sản phẩm & tồn kho [{prod.Sku}] {prod.Name}");

                return $"Đã xóa mềm sản phẩm [{prod.Sku}] {prod.Name} và toàn bộ tồn kho chưa phát sinh đơn hoàn thành.";
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    // -------------------------------------------------------------------------
    // TÍNH NĂNG ẨN CHỈ DÀNH CHO ROLE MAIN (XÓA CỨNG TOÀN BỘ LUỒNG & XEM LOG SP)
    // -------------------------------------------------------------------------

    private void RequireMainRole(long actorId)
    {
        if (!IsMainDeveloperUser(actorId))
            throw new InvalidOperationException("Chức năng này chỉ dành riêng cho tài khoản quản trị cấp cao (Main).");
    }

    public ProductCascadeImpactVm GetProductCascadeImpact(long productId, long actorId = 0)
    {
        var effActor = actorId > 0 ? actorId : ActorId;
        RequireMainRole(effActor);

        using var c = Open();
        var p = Query(c, "SELECT id, sku, name, is_serialized FROM products WHERE id=$id",
            r => (Id: L(r, 0), Sku: S(r, 1), Name: S(r, 2), IsImei: L(r, 3) == 1), ("$id", productId)).SingleOrDefault();
        if (p.Id == 0)
            throw new InvalidOperationException("Không tìm thấy sản phẩm trong cơ sở dữ liệu.");

        var stockUnits = N(c, null, "SELECT COUNT(*) FROM stock_units WHERE product_id=$p", ("$p", productId));
        var qtyMoves = N(c, null, "SELECT COUNT(*) FROM quantity_movements WHERE product_id=$p", ("$p", productId));
        var invTxs = N(c, null, "SELECT COUNT(DISTINCT transaction_id) FROM inventory_transaction_lines WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)", ("$p", productId));
        var orders = N(c, null, @"SELECT COUNT(DISTINCT o.id)
            FROM v7_orders o
            LEFT JOIN v7_order_lines l ON l.order_id=o.id
            WHERE o.product_id=$p OR l.product_id=$p
               OR o.id IN (SELECT COALESCE(v7_order_id,0) FROM activations WHERE product_id=$p)
               OR o.id IN (SELECT COALESCE(r.v7_order_id,0) FROM renewals r JOIN activations a ON a.id=r.activation_id WHERE a.product_id=$p)",
            ("$p", productId));
        var compOrders = N(c, null, @"SELECT COUNT(DISTINCT o.id)
            FROM v7_orders o
            LEFT JOIN v7_order_lines l ON l.order_id=o.id
            WHERE o.status='COMPLETED' AND o.deleted_at IS NULL
              AND (o.product_id=$p OR l.product_id=$p
                   OR o.id IN (SELECT COALESCE(v7_order_id,0) FROM activations WHERE product_id=$p)
                   OR o.id IN (SELECT COALESCE(r.v7_order_id,0) FROM renewals r JOIN activations a ON a.id=r.activation_id WHERE a.product_id=$p))",
            ("$p", productId));
        var acts = N(c, null, "SELECT COUNT(*) FROM activations WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)", ("$p", productId));
        var rens = N(c, null, "SELECT COUNT(*) FROM renewals WHERE activation_id IN (SELECT id FROM activations WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p))", ("$p", productId));
        var invs = N(c, null, @"SELECT COUNT(DISTINCT i.id)
            FROM invoices i
            LEFT JOIN invoice_lines il ON il.invoice_id=i.id
            WHERE il.product_id=$p
               OR i.v7_order_id IN (SELECT o.id FROM v7_orders o LEFT JOIN v7_order_lines l ON l.order_id=o.id WHERE o.product_id=$p OR l.product_id=$p)
               OR i.renewal_id IN (SELECT id FROM renewals WHERE activation_id IN (SELECT id FROM activations WHERE product_id=$p))",
            ("$p", productId));
        var pays = N(c, null, @"SELECT COUNT(DISTINCT pa.payment_id)
            FROM payment_allocations pa
            WHERE pa.invoice_id IN (
                SELECT DISTINCT i.id FROM invoices i LEFT JOIN invoice_lines il ON il.invoice_id=i.id
                WHERE il.product_id=$p
                   OR i.v7_order_id IN (SELECT o.id FROM v7_orders o LEFT JOIN v7_order_lines l ON l.order_id=o.id WHERE o.product_id=$p OR l.product_id=$p)
                   OR i.renewal_id IN (SELECT id FROM renewals WHERE activation_id IN (SELECT id FROM activations WHERE product_id=$p))
            )", ("$p", productId));

        return new ProductCascadeImpactVm(p.Id, p.Sku, p.Name, p.IsImei, stockUnits, qtyMoves, invTxs, orders, compOrders, acts, rens, invs, pays);
    }

    private static void HardDeleteInvoiceTx(SqliteConnection c, SqliteTransaction t, long invId)
    {
        if (invId <= 0) return;
        var payIds = QueryAny(c, t, "SELECT payment_id FROM payment_allocations WHERE invoice_id=$i", r => L(r, 0), ("$i", invId));
        Exec(c, t, "DELETE FROM payment_allocations WHERE invoice_id=$i", ("$i", invId));
        foreach (var pid in payIds.Distinct())
        {
            if (N(c, t, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p", ("$p", pid)) == 0)
                Exec(c, t, "DELETE FROM payments WHERE id=$p", ("$p", pid));
        }
        Exec(c, t, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", invId));
        Exec(c, t, "DELETE FROM invoices WHERE id=$i", ("$i", invId));
    }

    private static void HardDeleteOrderCompletelyTx(SqliteConnection c, SqliteTransaction t, long orderId)
    {
        if (orderId <= 0) return;
        var ordInvIds = QueryAny(c, t, "SELECT id FROM invoices WHERE v7_order_id=$o", r => L(r, 0), ("$o", orderId));
        foreach (var invId in ordInvIds)
            HardDeleteInvoiceTx(c, t, invId);

        var ordPayIds = QueryAny(c, t, "SELECT id FROM payments WHERE v7_order_id=$o", r => L(r, 0), ("$o", orderId));
        foreach (var pid in ordPayIds)
        {
            if (N(c, t, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p", ("$p", pid)) == 0)
                Exec(c, t, "DELETE FROM payments WHERE id=$p", ("$p", pid));
            else
                Exec(c, t, "UPDATE payments SET v7_order_id=NULL WHERE id=$p", ("$p", pid));
        }

        Exec(c, t, "UPDATE stock_units SET consigned_order_id=NULL WHERE consigned_order_id=$o", ("$o", orderId));
        Exec(c, t, "UPDATE v7_orders SET parent_consignment_order_id=NULL WHERE parent_consignment_order_id=$o", ("$o", orderId));
        Exec(c, t, "UPDATE v7_order_lines SET consumed_by_order_id=NULL WHERE consumed_by_order_id=$o", ("$o", orderId));
        Exec(c, t, "UPDATE activations SET v7_order_id=NULL WHERE v7_order_id=$o", ("$o", orderId));
        Exec(c, t, "UPDATE renewals SET v7_order_id=NULL WHERE v7_order_id=$o", ("$o", orderId));
        Exec(c, t, "DELETE FROM v7_stock_effects WHERE order_id=$o", ("$o", orderId));
        Exec(c, t, "DELETE FROM quantity_movements WHERE ref_type IN ('V7_ORDER','V7_ORDER_CANCEL','V7_CONSIGN_OUT','V7_CONSIGN_RETURN') AND ref_id=$o", ("$o", orderId));
        Exec(c, t, "UPDATE v7_orders SET status='CANCELLED' WHERE id=$o AND status='COMPLETED'", ("$o", orderId));
        Exec(c, t, "DELETE FROM v7_order_events WHERE order_id=$o", ("$o", orderId));
        Exec(c, t, "DELETE FROM v7_order_lines WHERE order_id=$o", ("$o", orderId));
        Exec(c, t, "DELETE FROM v7_orders WHERE id=$o", ("$o", orderId));
    }

    public string HardDeleteQuantityMovementCascade(long movementId, long actorId = 0)
    {
        var effActor = actorId > 0 ? actorId : ActorId;
        RequireMainRole(effActor);

        var prevActor = ActorId;
        ActorId = effActor;
        using var scope = AuditRuntime.As(effActor);
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();
        try
        {
            return Tx((c, t) =>
            {
                var cur = QueryTx(c, t, @"SELECT q.id, COALESCE(q.document_no,''), q.product_id, q.delta_qty,
                        COALESCE(q.movement_type,''), COALESCE(q.ref_type,''), COALESCE(q.ref_id,0), COALESCE(q.occurred_at,''), COALESCE(p.sku,'')
                    FROM quantity_movements q
                    JOIN products p ON p.id=q.product_id
                    WHERE q.id=$id",
                    r => (Id: L(r, 0), Doc: S(r, 1), ProdId: L(r, 2), Delta: L(r, 3),
                          Type: S(r, 4), RefType: S(r, 5), RefId: L(r, 6), Occ: S(r, 7), Sku: S(r, 8)),
                    ("$id", movementId)).SingleOrDefault();

                if (cur.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy giao dịch số lượng để xóa cứng.");

                string extraMsg = "";
                if (cur.RefType is "V7_ORDER" or "V7_ORDER_CANCEL" or "V7_CONSIGN_OUT" or "V7_CONSIGN_RETURN" && cur.RefId > 0)
                {
                    var ord = QueryTx(c, t, "SELECT id, code FROM v7_orders WHERE id=$o", r => (Id: L(r, 0), Code: S(r, 1)), ("$o", cur.RefId)).FirstOrDefault();
                    if (ord.Id > 0)
                    {
                        var otherProdId = N(c, t, "SELECT COALESCE((SELECT product_id FROM v7_order_lines WHERE order_id=$o AND product_id<>$p AND deleted_at IS NULL ORDER BY id ASC LIMIT 1), 0)",
                            ("$o", ord.Id), ("$p", cur.ProdId));
                        if (otherProdId == 0)
                        {
                            HardDeleteOrderCompletelyTx(c, t, ord.Id);
                            extraMsg = $" · Đã xóa cứng luôn Đơn hàng {ord.Code} và toàn bộ công nợ gắn kèm";
                        }
                        else
                        {
                            var removedFee = N(c, t, "SELECT COALESCE(SUM(quantity * COALESCE(installer_fee_vnd,0)),0) FROM v7_order_lines WHERE order_id=$o AND product_id=$p AND deleted_at IS NULL",
                                ("$o", ord.Id), ("$p", cur.ProdId));
                            Exec(c, t, "DELETE FROM v7_order_lines WHERE order_id=$o AND product_id=$p", ("$o", ord.Id), ("$p", cur.ProdId));
                            Exec(c, t, "UPDATE v7_orders SET product_id=$np WHERE id=$o AND product_id=$p", ("$np", otherProdId), ("$o", ord.Id), ("$p", cur.ProdId));
                            RecalculateV7OrderHeaderFromLines(c, t, ord.Id);

                            var saleInvs = QueryTx(c, t, "SELECT id FROM invoices WHERE v7_order_id=$o AND invoice_type='SALE'", r => L(r, 0), ("$o", ord.Id));
                            foreach (var sinv in saleInvs)
                            {
                                Exec(c, t, "DELETE FROM invoice_lines WHERE invoice_id=$i AND product_id=$p", ("$i", sinv), ("$p", cur.ProdId));
                                var remAmt = N(c, t, "SELECT COALESCE(SUM(quantity * unit_price_vnd),0) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", sinv));
                                if (remAmt <= 0) HardDeleteInvoiceTx(c, t, sinv);
                                else
                                {
                                    Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", remAmt), ("$i", sinv));
                                    RecalculateInvoiceSettlementStatus(c, t, sinv);
                                }
                            }
                            if (removedFee > 0)
                            {
                                var srvInv = QueryTx(c, t, "SELECT id, amount_vnd FROM invoices WHERE v7_order_id=$o AND invoice_type='SERVICE' ORDER BY id DESC LIMIT 1",
                                    r => (Id: L(r, 0), Amt: L(r, 1)), ("$o", ord.Id)).FirstOrDefault();
                                if (srvInv.Id > 0)
                                {
                                    var nextFee = Math.Max(0, srvInv.Amt - removedFee);
                                    if (nextFee <= 0) HardDeleteInvoiceTx(c, t, srvInv.Id);
                                    else
                                    {
                                        Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", nextFee), ("$i", srvInv.Id));
                                        Exec(c, t, "UPDATE invoice_lines SET unit_price_vnd=$amt WHERE invoice_id=$i", ("$amt", nextFee), ("$i", srvInv.Id));
                                        RecalculateInvoiceSettlementStatus(c, t, srvInv.Id);
                                    }
                                }
                            }
                            extraMsg = $" · Đã gỡ SP [{cur.Sku}] khỏi Đơn {ord.Code} & tính lại công nợ";
                        }
                    }
                }
                else if (string.Equals(cur.Type, "RECEIVE", StringComparison.OrdinalIgnoreCase) && cur.Delta > 0)
                {
                    var invId = FindLinkedQuantityPurchaseInvoiceId(c, t, cur.RefType, cur.RefId, cur.ProdId, Math.Abs(cur.Delta), cur.Occ);
                    if (invId > 0)
                    {
                        var invNo = QueryTx(c, t, "SELECT invoice_no FROM invoices WHERE id=$i", r => S(r, 0), ("$i", invId)).FirstOrDefault() ?? "";
                        Exec(c, t, "DELETE FROM invoice_lines WHERE invoice_id=$i AND product_id=$p", ("$i", invId), ("$p", cur.ProdId));
                        if (N(c, t, "SELECT COUNT(*) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId)) == 0)
                        {
                            HardDeleteInvoiceTx(c, t, invId);
                            extraMsg = $" · Đã xóa cứng chứng từ công nợ NCC {invNo}";
                        }
                        else
                        {
                            var remAmt = N(c, t, "SELECT COALESCE(SUM(quantity * unit_price_vnd),0) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId));
                            Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", remAmt), ("$i", invId));
                            RecalculateInvoiceSettlementStatus(c, t, invId);
                            extraMsg = $" · Đã cập nhật lại chứng từ công nợ NCC {invNo}";
                        }
                    }
                }

                Exec(c, t, "DELETE FROM quantity_movements WHERE id=$id", ("$id", cur.Id));
                return $"[Main] Đã xóa cứng phiếu {cur.Doc} [{cur.Sku}]{extraMsg}.";
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public string HardDeleteImeiStockUnitCascade(long stockUnitId, long actorId = 0)
    {
        var effActor = actorId > 0 ? actorId : ActorId;
        RequireMainRole(effActor);

        var prevActor = ActorId;
        ActorId = effActor;
        using var scope = AuditRuntime.As(effActor);
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();
        try
        {
            var result = Tx((c, t) =>
            {
                var cur = QueryTx(c, t, @"SELECT u.id, u.product_id, u.imei, COALESCE(p.sku,'')
                    FROM stock_units u
                    JOIN products p ON p.id=u.product_id
                    WHERE u.id=$id",
                    r => (Id: L(r, 0), ProdId: L(r, 1), Imei: S(r, 2), Sku: S(r, 3)),
                    ("$id", stockUnitId)).SingleOrDefault();

                if (cur.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy thiết bị IMEI để xóa cứng.");

                var cleanImei = StripDelSuffix(cur.Imei);

                // 1. Bảo hành gắn với stock_unit
                Exec(c, t, "DELETE FROM warranty_events WHERE case_id IN (SELECT id FROM warranty_cases WHERE stock_unit_id=$s)", ("$s", cur.Id));
                Exec(c, t, "DELETE FROM warranty_cases WHERE stock_unit_id=$s", ("$s", cur.Id));

                // 2. Kích hoạt & Gia hạn gắn với stock_unit
                var actIds = QueryTx(c, t, "SELECT id FROM activations WHERE stock_unit_id=$s", r => L(r, 0), ("$s", cur.Id));
                foreach (var aid in actIds)
                {
                    var renRows = QueryTx(c, t, "SELECT id, amount_vnd, COALESCE(v7_order_id,0), COALESCE(deleted_at,'') FROM renewals WHERE activation_id=$a",
                        r => (Id: L(r, 0), Amt: L(r, 1), RenOrdId: L(r, 2), DelAt: S(r, 3)), ("$a", aid));
                    foreach (var ren in renRows)
                    {
                        var renInvIds = QueryTx(c, t, "SELECT id FROM invoices WHERE renewal_id=$r", r => L(r, 0), ("$r", ren.Id));
                        foreach (var invId in renInvIds) HardDeleteInvoiceTx(c, t, invId);
                        Exec(c, t, "UPDATE v7_order_lines SET renewal_id=NULL, activation_id=NULL WHERE renewal_id=$r OR activation_id=$a", ("$r", ren.Id), ("$a", aid));
                        Exec(c, t, "DELETE FROM renewals WHERE id=$r", ("$r", ren.Id));

                        if (ren.RenOrdId > 0 && N(c, t, "SELECT COUNT(*) FROM v7_orders WHERE id=$ro", ("$ro", ren.RenOrdId)) > 0)
                        {
                            if (N(c, t, "SELECT COUNT(*) FROM renewals WHERE v7_order_id=$ro", ("$ro", ren.RenOrdId)) == 0)
                            {
                                HardDeleteOrderCompletelyTx(c, t, ren.RenOrdId);
                            }
                            else
                            {
                                Exec(c, t, "DELETE FROM v7_order_lines WHERE order_id=$ro AND LOWER(TRIM(COALESCE(imei,'')))=LOWER($im)", ("$ro", ren.RenOrdId), ("$im", cleanImei));
                                RecalculateV7OrderHeaderFromLines(c, t, ren.RenOrdId);
                                var grpInvs = QueryTx(c, t, "SELECT id, amount_vnd FROM invoices WHERE v7_order_id=$ro AND invoice_type='RENEWAL'",
                                    r => (Id: L(r, 0), Amt: L(r, 1)), ("$ro", ren.RenOrdId));
                                foreach (var ginv in grpInvs)
                                {
                                    var nextAmt = string.IsNullOrWhiteSpace(ren.DelAt) ? Math.Max(0, ginv.Amt - ren.Amt) : ginv.Amt;
                                    if (nextAmt <= 0) HardDeleteInvoiceTx(c, t, ginv.Id);
                                    else
                                    {
                                        Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", nextAmt), ("$i", ginv.Id));
                                        RecalculateInvoiceSettlementStatus(c, t, ginv.Id);
                                    }
                                }
                            }
                        }
                    }
                    Exec(c, t, "UPDATE v7_order_lines SET activation_id=NULL WHERE activation_id=$a", ("$a", aid));
                }

                var linkedOrders = QueryTx(c, t, @"SELECT DISTINCT order_id FROM (
                    SELECT order_id FROM v7_order_lines WHERE stock_unit_id=$s OR LOWER(TRIM(COALESCE(imei,'')))=LOWER($im)
                    UNION
                    SELECT COALESCE(v7_order_id,0) AS order_id FROM activations WHERE stock_unit_id=$s
                    UNION
                    SELECT COALESCE(consigned_order_id,0) AS order_id FROM stock_units WHERE id=$s
                ) WHERE order_id > 0", r => L(r, 0), ("$s", cur.Id), ("$im", cleanImei));

                Exec(c, t, "DELETE FROM v7_stock_effects WHERE stock_unit_id=$s", ("$s", cur.Id));
                Exec(c, t, "UPDATE v7_order_lines SET stock_unit_id=NULL WHERE stock_unit_id=$s", ("$s", cur.Id));
                Exec(c, t, "DELETE FROM activations WHERE stock_unit_id=$s", ("$s", cur.Id));

                // 3. Đơn hàng SO7 / TM7 / KG7 liên quan
                int deletedOrders = 0;
                foreach (var ordId in linkedOrders)
                {
                    if (N(c, t, "SELECT COUNT(*) FROM v7_orders WHERE id=$o", ("$o", ordId)) == 0) continue;
                    var matchingLines = QueryTx(c, t, @"SELECT id, quantity, unit_price_vnd, COALESCE(installer_fee_vnd,0), COALESCE(deleted_at,'')
                        FROM v7_order_lines
                        WHERE order_id=$o AND (LOWER(TRIM(COALESCE(imei,'')))=LOWER($im) OR (product_id=$p AND (SELECT COUNT(*) FROM v7_order_lines WHERE order_id=$o)=1))",
                        r => (Id: L(r, 0), Qty: L(r, 1), Price: L(r, 2), Fee: L(r, 3), DelAt: S(r, 4)),
                        ("$o", ordId), ("$im", cleanImei), ("$p", cur.ProdId));

                    var totalLines = N(c, t, "SELECT COUNT(*) FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL", ("$o", ordId));
                    var activeMatching = matchingLines.Count(x => string.IsNullOrWhiteSpace(x.DelAt));

                    if (totalLines <= Math.Max(1, activeMatching) && N(c, t, "SELECT COUNT(*) FROM v7_order_lines WHERE order_id=$o AND product_id<>$p AND deleted_at IS NULL", ("$o", ordId), ("$p", cur.ProdId)) == 0)
                    {
                        HardDeleteOrderCompletelyTx(c, t, ordId);
                        deletedOrders++;
                    }
                    else if (matchingLines.Count > 0)
                    {
                        var removedPrice = matchingLines.Where(x => string.IsNullOrWhiteSpace(x.DelAt)).Sum(x => x.Qty * x.Price);
                        var removedFee = matchingLines.Where(x => string.IsNullOrWhiteSpace(x.DelAt)).Sum(x => x.Qty * x.Fee);
                        foreach (var ml in matchingLines)
                            Exec(c, t, "DELETE FROM v7_order_lines WHERE id=$lid", ("$lid", ml.Id));

                        var firstRemProd = N(c, t, "SELECT COALESCE((SELECT product_id FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL ORDER BY id ASC LIMIT 1), 0)", ("$o", ordId));
                        if (firstRemProd > 0)
                            Exec(c, t, "UPDATE v7_orders SET product_id=$np WHERE id=$o", ("$np", firstRemProd), ("$o", ordId));
                        RecalculateV7OrderHeaderFromLines(c, t, ordId);

                        if (removedPrice > 0)
                        {
                            var saleInv = QueryTx(c, t, "SELECT id, amount_vnd FROM invoices WHERE v7_order_id=$o AND invoice_type='SALE' ORDER BY id DESC LIMIT 1",
                                r => (Id: L(r, 0), Amt: L(r, 1)), ("$o", ordId)).FirstOrDefault();
                            if (saleInv.Id > 0)
                            {
                                var nextAmt = Math.Max(0, saleInv.Amt - removedPrice);
                                if (nextAmt <= 0) HardDeleteInvoiceTx(c, t, saleInv.Id);
                                else
                                {
                                    var il = QueryTx(c, t, "SELECT id, quantity FROM invoice_lines WHERE invoice_id=$i AND product_id=$p ORDER BY id DESC LIMIT 1",
                                        r => (Id: L(r, 0), Qty: L(r, 1)), ("$i", saleInv.Id), ("$p", cur.ProdId)).FirstOrDefault();
                                    if (il.Id > 0)
                                    {
                                        if (il.Qty > 1) Exec(c, t, "UPDATE invoice_lines SET quantity=quantity-1 WHERE id=$id", ("$id", il.Id));
                                        else Exec(c, t, "DELETE FROM invoice_lines WHERE id=$id", ("$id", il.Id));
                                    }
                                    Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", nextAmt), ("$i", saleInv.Id));
                                    RecalculateInvoiceSettlementStatus(c, t, saleInv.Id);
                                }
                            }
                        }
                        if (removedFee > 0)
                        {
                            var srvInv = QueryTx(c, t, "SELECT id, amount_vnd FROM invoices WHERE v7_order_id=$o AND invoice_type='SERVICE' ORDER BY id DESC LIMIT 1",
                                r => (Id: L(r, 0), Amt: L(r, 1)), ("$o", ordId)).FirstOrDefault();
                            if (srvInv.Id > 0)
                            {
                                var nextFee = Math.Max(0, srvInv.Amt - removedFee);
                                if (nextFee <= 0) HardDeleteInvoiceTx(c, t, srvInv.Id);
                                else
                                {
                                    Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", nextFee), ("$i", srvInv.Id));
                                    Exec(c, t, "UPDATE invoice_lines SET unit_price_vnd=$amt WHERE invoice_id=$i", ("$amt", nextFee), ("$i", srvInv.Id));
                                    RecalculateInvoiceSettlementStatus(c, t, srvInv.Id);
                                }
                            }
                        }
                    }
                }

                // 4. Phiếu nhập / xuất kho IMEI & Công nợ NCC PURCHASE
                var recvTx = QueryTx(c, t, @"SELECT tx.id, tx.code, COALESCE(tl.unit_cost_snapshot_vnd,0)
                    FROM inventory_transaction_lines tl
                    JOIN inventory_transactions tx ON tx.id=tl.transaction_id
                    WHERE tl.stock_unit_id=$s AND tx.movement_type='RECEIVE'
                    ORDER BY tl.id DESC LIMIT 1",
                    r => (TxId: L(r, 0), Code: S(r, 1), Cost: L(r, 2)), ("$s", cur.Id)).FirstOrDefault();

                if (recvTx.TxId > 0 && !string.IsNullOrWhiteSpace(recvTx.Code))
                {
                    var purInv = QueryTx(c, t, @"SELECT id, amount_vnd FROM invoices
                        WHERE invoice_type='PURCHASE' AND (notes LIKE '%(' || $code || ')%' OR EXISTS (SELECT 1 FROM invoice_lines il WHERE il.invoice_id=invoices.id AND il.description LIKE '%(' || $code || ')%'))
                        ORDER BY id DESC LIMIT 1",
                        r => (Id: L(r, 0), Amt: L(r, 1)), ("$code", recvTx.Code)).FirstOrDefault();
                    if (purInv.Id > 0)
                    {
                        var line = QueryTx(c, t, "SELECT id, quantity, unit_price_vnd FROM invoice_lines WHERE invoice_id=$i AND product_id=$p ORDER BY id DESC LIMIT 1",
                            r => (Id: L(r, 0), Qty: L(r, 1), Price: L(r, 2)), ("$i", purInv.Id), ("$p", cur.ProdId)).FirstOrDefault();
                        if (line.Id > 0)
                        {
                            var deduct = line.Price > 0 ? line.Price : recvTx.Cost;
                            var nextAmt = Math.Max(0, purInv.Amt - deduct);
                            if (line.Qty <= 1 && nextAmt <= 0)
                                HardDeleteInvoiceTx(c, t, purInv.Id);
                            else
                            {
                                if (line.Qty > 1) Exec(c, t, "UPDATE invoice_lines SET quantity=quantity-1 WHERE id=$id", ("$id", line.Id));
                                else Exec(c, t, "DELETE FROM invoice_lines WHERE id=$id", ("$id", line.Id));
                                Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", nextAmt), ("$i", purInv.Id));
                                RecalculateInvoiceSettlementStatus(c, t, purInv.Id);
                            }
                        }
                    }
                }

                var txIds = QueryTx(c, t, "SELECT DISTINCT transaction_id FROM inventory_transaction_lines WHERE stock_unit_id=$s", r => L(r, 0), ("$s", cur.Id));
                Exec(c, t, "DELETE FROM inventory_transaction_lines WHERE stock_unit_id=$s", ("$s", cur.Id));
                foreach (var txId in txIds)
                {
                    if (N(c, t, "SELECT COUNT(*) FROM inventory_transaction_lines WHERE transaction_id=$t", ("$t", txId)) == 0)
                        Exec(c, t, "DELETE FROM inventory_transactions WHERE id=$t", ("$t", txId));
                }

                Exec(c, t, "DELETE FROM stock_count_imei_lines WHERE stock_unit_id=$s", ("$s", cur.Id));
                Exec(c, t, "DELETE FROM stock_units WHERE id=$s", ("$s", cur.Id));
                return $"[Main] Đã xóa cứng hoàn toàn IMEI {cleanImei} [{cur.Sku}] (gỡ {actIds.Count} kích hoạt, xóa cứng {deletedOrders} đơn hàng liên quan).";
            });
            NotifyDevicesChanged();
            return result;
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public string HardPurgeProductCascade(long productId, bool deleteProductMaster, long actorId = 0)
    {
        var effActor = actorId > 0 ? actorId : ActorId;
        RequireMainRole(effActor);

        var prevActor = ActorId;
        ActorId = effActor;
        using var scope = AuditRuntime.As(effActor);
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();
        try
        {
            var result = Tx((c, t) =>
            {
                var prod = QueryTx(c, t, "SELECT id, sku, name FROM products WHERE id=$id",
                    r => (Id: L(r, 0), Sku: S(r, 1), Name: S(r, 2)), ("$id", productId)).SingleOrDefault();
                if (prod.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy sản phẩm trong cơ sở dữ liệu.");

                // 1. Tập hợp toàn bộ thực thể liên quan tới productId
                var stockIds = QueryTx(c, t, "SELECT id FROM stock_units WHERE product_id=$p", r => L(r, 0), ("$p", productId));
                var actIds = QueryTx(c, t, @"SELECT id FROM activations
                    WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)",
                    r => L(r, 0), ("$p", productId));
                var renRows = QueryTx(c, t, @"SELECT id, COALESCE(v7_order_id,0), amount_vnd, COALESCE(deleted_at,'')
                    FROM renewals
                    WHERE activation_id IN (SELECT id FROM activations WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p))",
                    r => (Id: L(r, 0), OrdId: L(r, 1), Amt: L(r, 2), DelAt: S(r, 3)), ("$p", productId));

                var affectedOrderIds = QueryTx(c, t, @"SELECT DISTINCT oid FROM (
                    SELECT id AS oid FROM v7_orders WHERE product_id=$p
                    UNION
                    SELECT order_id AS oid FROM v7_order_lines WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)
                    UNION
                    SELECT COALESCE(v7_order_id,0) AS oid FROM activations WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)
                    UNION
                    SELECT COALESCE(r.v7_order_id,0) AS oid FROM renewals r JOIN activations a ON a.id=r.activation_id WHERE a.product_id=$p OR a.stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)
                    UNION
                    SELECT COALESCE(ref_id,0) AS oid FROM quantity_movements WHERE product_id=$p AND ref_type IN ('V7_ORDER','V7_ORDER_CANCEL','V7_CONSIGN_OUT','V7_CONSIGN_RETURN')
                ) WHERE oid > 0", r => L(r, 0), ("$p", productId));

                // 2. Xóa cứng Bảo hành (warranty_events -> warranty_cases)
                Exec(c, t, @"DELETE FROM warranty_events WHERE case_id IN (
                    SELECT id FROM warranty_cases WHERE stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p))",
                    ("$p", productId));
                Exec(c, t, "DELETE FROM warranty_cases WHERE stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)",
                    ("$p", productId));

                // 3. Xóa cứng Gia hạn (renewals) & hóa đơn gắn trực tiếp renewal_id
                foreach (var ren in renRows)
                {
                    var renInvs = QueryTx(c, t, "SELECT id FROM invoices WHERE renewal_id=$r", r => L(r, 0), ("$r", ren.Id));
                    foreach (var invId in renInvs)
                        HardDeleteInvoiceTx(c, t, invId);
                    Exec(c, t, "UPDATE v7_order_lines SET renewal_id=NULL WHERE renewal_id=$r", ("$r", ren.Id));
                    Exec(c, t, "DELETE FROM renewals WHERE id=$r", ("$r", ren.Id));
                }

                // 4. Ngắt tham chiếu & xóa cứng Kích hoạt (activations) + v7_stock_effects của stock_units
                Exec(c, t, @"UPDATE v7_order_lines SET activation_id=NULL
                    WHERE activation_id IN (SELECT id FROM activations WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p))",
                    ("$p", productId));
                Exec(c, t, "UPDATE v7_order_lines SET stock_unit_id=NULL WHERE stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)",
                    ("$p", productId));
                Exec(c, t, "DELETE FROM v7_stock_effects WHERE stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)",
                    ("$p", productId));
                Exec(c, t, "DELETE FROM activations WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)",
                    ("$p", productId));

                // 5. Xử lý toàn bộ Đơn hàng (v7_orders): xóa cứng đơn chỉ chứa SP này, hoặc gỡ dòng & tính lại đơn đa SP
                int deletedOrders = 0;
                int updatedMultiOrders = 0;
                foreach (var ordId in affectedOrderIds)
                {
                    if (N(c, t, "SELECT COUNT(*) FROM v7_orders WHERE id=$o", ("$o", ordId)) == 0)
                        continue;

                    var otherLines = QueryTx(c, t, "SELECT id, product_id, COALESCE(deleted_at,'') FROM v7_order_lines WHERE order_id=$o AND product_id<>$p ORDER BY CASE WHEN deleted_at IS NULL THEN 0 ELSE 1 END, id ASC",
                        r => (Id: L(r, 0), ProdId: L(r, 1), DelAt: S(r, 2)), ("$o", ordId), ("$p", productId));
                    var hasActiveOtherLines = otherLines.Any(x => string.IsNullOrWhiteSpace(x.DelAt));
                    var hasOtherRenewals = N(c, t, "SELECT COUNT(*) FROM renewals WHERE v7_order_id=$o", ("$o", ordId)) > 0;

                    if (!hasActiveOtherLines && !hasOtherRenewals)
                    {
                        HardDeleteOrderCompletelyTx(c, t, ordId);
                        deletedOrders++;
                    }
                    else
                    {
                        var removedPrice = N(c, t, "SELECT COALESCE(SUM(quantity * unit_price_vnd),0) FROM v7_order_lines WHERE order_id=$o AND product_id=$p AND deleted_at IS NULL",
                            ("$o", ordId), ("$p", productId));
                        var removedFee = N(c, t, "SELECT COALESCE(SUM(quantity * COALESCE(installer_fee_vnd,0)),0) FROM v7_order_lines WHERE order_id=$o AND product_id=$p AND deleted_at IS NULL",
                            ("$o", ordId), ("$p", productId));

                        Exec(c, t, "DELETE FROM v7_order_lines WHERE order_id=$o AND product_id=$p", ("$o", ordId), ("$p", productId));
                        Exec(c, t, "DELETE FROM quantity_movements WHERE product_id=$p AND ref_type IN ('V7_ORDER','V7_ORDER_CANCEL','V7_CONSIGN_OUT','V7_CONSIGN_RETURN') AND ref_id=$o",
                            ("$p", productId), ("$o", ordId));

                        var replacementProdId = otherLines.FirstOrDefault().ProdId;
                        if (replacementProdId <= 0)
                            replacementProdId = N(c, t, "SELECT COALESCE((SELECT a.product_id FROM renewals r JOIN activations a ON a.id=r.activation_id WHERE r.v7_order_id=$o AND a.product_id<>$p LIMIT 1), 0)", ("$o", ordId), ("$p", productId));
                        if (replacementProdId > 0)
                            Exec(c, t, "UPDATE v7_orders SET product_id=$np WHERE id=$o AND product_id=$p", ("$np", replacementProdId), ("$o", ordId), ("$p", productId));

                        RecalculateV7OrderHeaderFromLines(c, t, ordId);

                        // Cập nhật các chứng từ công nợ (SALE / RENEWAL / SERVICE) của đơn đa sản phẩm
                        var ordInvs = QueryTx(c, t, "SELECT id, invoice_type, amount_vnd FROM invoices WHERE v7_order_id=$o",
                            r => (Id: L(r, 0), Type: S(r, 1), Amt: L(r, 2)), ("$o", ordId));
                        foreach (var oinv in ordInvs)
                        {
                            Exec(c, t, "DELETE FROM invoice_lines WHERE invoice_id=$i AND product_id=$p", ("$i", oinv.Id), ("$p", productId));
                            if (string.Equals(oinv.Type, "SERVICE", StringComparison.OrdinalIgnoreCase))
                            {
                                var nextFee = Math.Max(0, oinv.Amt - removedFee);
                                if (nextFee <= 0) HardDeleteInvoiceTx(c, t, oinv.Id);
                                else
                                {
                                    Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", nextFee), ("$i", oinv.Id));
                                    Exec(c, t, "UPDATE invoice_lines SET unit_price_vnd=$amt WHERE invoice_id=$i", ("$amt", nextFee), ("$i", oinv.Id));
                                    RecalculateInvoiceSettlementStatus(c, t, oinv.Id);
                                }
                            }
                            else
                            {
                                var activeLineCount = N(c, t, "SELECT COUNT(*) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", oinv.Id));
                                var remLineSum = N(c, t, "SELECT COALESCE(SUM(quantity * unit_price_vnd),0) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", oinv.Id));
                                var nextAmt = activeLineCount > 0 ? remLineSum : Math.Max(0, oinv.Amt - removedPrice);
                                if (nextAmt <= 0) HardDeleteInvoiceTx(c, t, oinv.Id);
                                else
                                {
                                    Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", nextAmt), ("$i", oinv.Id));
                                    RecalculateInvoiceSettlementStatus(c, t, oinv.Id);
                                }
                            }
                        }
                        updatedMultiOrders++;
                    }
                }

                // 6. Dọn sạch toàn bộ chứng từ công nợ còn lại chứa product_id (bao gồm PURCHASE NK-..., hóa đơn lẻ & bảng kê NCC đa dòng)
                int deletedInvoices = 0;
                var prodInvIds = QueryTx(c, t, @"SELECT DISTINCT invoice_id FROM invoice_lines WHERE product_id=$p
                    UNION
                    SELECT DISTINCT COALESCE(ref_id,0) FROM quantity_movements WHERE product_id=$p AND ref_type='PURCHASE_INVOICE' AND COALESCE(ref_id,0)>0",
                    r => L(r, 0), ("$p", productId));

                // Cũng bắt luôn các hóa đơn PURCHASE NK-... cũ tạo từ Receive IMEI của sản phẩm này
                var recvCodes = QueryTx(c, t, @"SELECT DISTINCT tx.code
                    FROM inventory_transactions tx
                    JOIN inventory_transaction_lines tl ON tl.transaction_id=tx.id
                    WHERE tx.movement_type='RECEIVE' AND (tl.product_id=$p OR tl.stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p))",
                    r => S(r, 0), ("$p", productId));
                foreach (var rcode in recvCodes.Where(x => !string.IsNullOrWhiteSpace(x)))
                {
                    var matchedPurIds = QueryTx(c, t, "SELECT id FROM invoices WHERE invoice_type='PURCHASE' AND notes LIKE '%(' || $code || ')%'",
                        r => L(r, 0), ("$code", rcode));
                    prodInvIds.AddRange(matchedPurIds);
                }

                foreach (var invId in prodInvIds.Where(x => x > 0).Distinct())
                {
                    if (N(c, t, "SELECT COUNT(*) FROM invoices WHERE id=$i", ("$i", invId)) == 0) continue;
                    Exec(c, t, "DELETE FROM invoice_lines WHERE invoice_id=$i AND product_id=$p", ("$i", invId), ("$p", productId));
                    var remActiveLines = N(c, t, "SELECT COUNT(*) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId));
                    if (remActiveLines == 0)
                    {
                        HardDeleteInvoiceTx(c, t, invId);
                        deletedInvoices++;
                    }
                    else
                    {
                        var nextAmt = N(c, t, "SELECT COALESCE(SUM(quantity * unit_price_vnd),0) FROM invoice_lines WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId));
                        if (nextAmt <= 0)
                        {
                            HardDeleteInvoiceTx(c, t, invId);
                            deletedInvoices++;
                        }
                        else
                        {
                            Exec(c, t, "UPDATE invoices SET amount_vnd=$amt WHERE id=$i", ("$amt", nextAmt), ("$i", invId));
                            RecalculateInvoiceSettlementStatus(c, t, invId);
                        }
                    }
                }

                // 7. Xóa cứng toàn bộ phiếu nhập/xuất IMEI (inventory_transaction_lines & inventory_transactions rỗng)
                var invTxIds = QueryTx(c, t, @"SELECT DISTINCT transaction_id FROM inventory_transaction_lines
                    WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)",
                    r => L(r, 0), ("$p", productId));
                Exec(c, t, @"DELETE FROM inventory_transaction_lines
                    WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)",
                    ("$p", productId));
                int deletedTxs = 0;
                foreach (var txId in invTxIds)
                {
                    if (N(c, t, "SELECT COUNT(*) FROM inventory_transaction_lines WHERE transaction_id=$t", ("$t", txId)) == 0)
                    {
                        Exec(c, t, "DELETE FROM inventory_transactions WHERE id=$t", ("$t", txId));
                        deletedTxs++;
                    }
                }

                // 8. Xóa cứng toàn bộ stock_count_imei_lines, stock_units, quantity_movements, quantity_count_lines & purchase_order_lines
                var imeiCntIds = QueryTx(c, t, @"SELECT DISTINCT count_id FROM stock_count_imei_lines
                    WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)",
                    r => L(r, 0), ("$p", productId));
                Exec(c, t, @"DELETE FROM stock_count_imei_lines
                    WHERE product_id=$p OR stock_unit_id IN (SELECT id FROM stock_units WHERE product_id=$p)",
                    ("$p", productId));
                Exec(c, t, "DELETE FROM stock_units WHERE product_id=$p", ("$p", productId));
                Exec(c, t, "DELETE FROM quantity_movements WHERE product_id=$p", ("$p", productId));

                var cntIds = QueryTx(c, t, "SELECT DISTINCT count_id FROM quantity_count_lines WHERE product_id=$p", r => L(r, 0), ("$p", productId));
                cntIds.AddRange(imeiCntIds);
                Exec(c, t, "DELETE FROM quantity_count_lines WHERE product_id=$p", ("$p", productId));
                foreach (var cid in cntIds.Distinct())
                {
                    if (N(c, t, "SELECT COUNT(*) FROM quantity_count_lines WHERE count_id=$c", ("$c", cid)) == 0
                        && N(c, t, "SELECT COUNT(*) FROM stock_count_imei_lines WHERE count_id=$c", ("$c", cid)) == 0)
                        Exec(c, t, "DELETE FROM quantity_counts WHERE id=$c", ("$c", cid));
                }

                var poIds = QueryTx(c, t, "SELECT DISTINCT po_id FROM purchase_order_lines WHERE product_id=$p", r => L(r, 0), ("$p", productId));
                Exec(c, t, "DELETE FROM purchase_order_lines WHERE product_id=$p", ("$p", productId));
                foreach (var poid in poIds)
                {
                    if (N(c, t, "SELECT COUNT(*) FROM purchase_order_lines WHERE po_id=$p", ("$p", poid)) == 0)
                    {
                        Exec(c, t, "DELETE FROM goods_receipts WHERE po_id=$p", ("$p", poid));
                        Exec(c, t, "DELETE FROM purchase_orders WHERE id=$p", ("$p", poid));
                    }
                }

                // 9. Nếu IT chọn xóa luôn cả danh mục Sản phẩm gốc (Mode B)
                if (deleteProductMaster)
                {
                    Exec(c, t, "DELETE FROM v7_group_prices WHERE product_id=$p", ("$p", productId));
                    Exec(c, t, "DELETE FROM v7_supplier_group_prices WHERE product_id=$p", ("$p", productId));
                    Exec(c, t, "DELETE FROM v7_installer_product_rates WHERE product_id=$p", ("$p", productId));
                    Exec(c, t, "DELETE FROM product_catalog_metadata WHERE product_id=$p", ("$p", productId));
                    Exec(c, t, "DELETE FROM products WHERE id=$p", ("$p", productId));
                    return $"[Main] Đã XÓA CỨNG TOÀN BỘ sản phẩm [{prod.Sku}] {prod.Name} khỏi DB (xóa {stockIds.Count} IMEI, {deletedTxs} phiếu kho, {deletedOrders} đơn hàng, tính lại {updatedMultiOrders} đơn đa SP, dọn {actIds.Count} kích hoạt & {deletedInvoices} chứng từ công nợ).";
                }

                return $"[Main] Đã XÓA CỨNG toàn bộ giao dịch & đơn hàng của [{prod.Sku}] {prod.Name} về 0 (xóa {stockIds.Count} IMEI, {deletedTxs} phiếu kho, {deletedOrders} đơn hàng, tính lại {updatedMultiOrders} đơn đa SP, dọn {actIds.Count} kích hoạt & {deletedInvoices} chứng từ công nợ; giữ lại mã sản phẩm trong Danh mục).";
            });
            NotifyDevicesChanged();
            return result;
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    private static string ScrubHiddenMainIdentifier(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text.Replace("vanlt_it", "Main", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatActorForMainLog(string username, string displayName)
    {
        var u = (username ?? "").Trim();
        var d = (displayName ?? "").Trim();
        if (string.Equals(u, "vanlt_it", StringComparison.OrdinalIgnoreCase))
            return "Main";
        if (!string.IsNullOrWhiteSpace(d) && !string.IsNullOrWhiteSpace(u))
            return ScrubHiddenMainIdentifier($"{d} ({u})");
        if (!string.IsNullOrWhiteSpace(d))
            return ScrubHiddenMainIdentifier(d);
        if (!string.IsNullOrWhiteSpace(u))
            return ScrubHiddenMainIdentifier(u);
        return "Hệ thống";
    }

    public List<ProductActionLogVm> GetProductActionLogs(long productId, int limit = 300, long actorId = 0)
    {
        var effActor = actorId > 0 ? actorId : ActorId;
        RequireMainRole(effActor);

        if (productId <= 0) return [];
        using var c = Open();

        var prod = Query(c, "SELECT id, sku, name FROM products WHERE id=$id",
            r => (Id: L(r, 0), Sku: S(r, 1), Name: S(r, 2)), ("$id", productId)).SingleOrDefault();
        if (prod.Id == 0) return [];

        var items = new List<ProductActionLogVm>();

        // 1. Nhật ký thao tác nghiệp vụ (audit_logs) trên sản phẩm, phiếu kho, đơn hàng, kích hoạt, chứng từ liên quan
        var auditRows = Query(c, @"SELECT al.id, COALESCE(al.occurred_at,''), COALESCE(u.username,''), COALESCE(u.display_name,''),
                COALESCE(al.action,''), COALESCE(al.entity,''), COALESCE(al.entity_id,0), COALESCE(al.details,'')
            FROM audit_logs al
            LEFT JOIN app_users u ON u.id=al.actor_user_id
            WHERE (al.entity='PRODUCT' AND al.entity_id=$p)
               OR (al.entity='INVENTORY_TX' AND al.entity_id IN (SELECT DISTINCT transaction_id FROM inventory_transaction_lines WHERE product_id=$p))
               OR (al.entity='ACTIVATION' AND al.entity_id IN (SELECT id FROM activations WHERE product_id=$p))
               OR (al.entity='INVOICE' AND al.entity_id IN (SELECT DISTINCT invoice_id FROM invoice_lines WHERE product_id=$p))
               OR (al.details LIKE '%' || $sku || '%')
            ORDER BY al.id DESC LIMIT $lim",
            r => (Id: L(r, 0), Occ: S(r, 1), User: S(r, 2), Name: S(r, 3), Act: S(r, 4), Ent: S(r, 5), EntId: L(r, 6), Det: S(r, 7)),
            ("$p", productId), ("$sku", prod.Sku), ("$lim", Math.Clamp(limit, 20, 500)));

        foreach (var a in auditRows)
        {
            var cat = a.Ent switch
            {
                "PRODUCT" => "Sản phẩm & Tồn kho",
                "INVENTORY_TX" => "Phiếu kho IMEI",
                "ACTIVATION" => "Thiết bị kích hoạt",
                "INVOICE" => "Công nợ kế toán",
                _ => VnLabels.AuditEntity(a.Ent)
            };
            items.Add(new ProductActionLogVm(
                a.Occ,
                FormatActorForMainLog(a.User, a.Name),
                cat,
                VnLabels.AuditAction(a.Act),
                a.EntId > 0 ? $"{a.Ent}#{a.EntId}" : prod.Sku,
                ScrubHiddenMainIdentifier(a.Det)));
        }

        // 2. Sổ giao dịch số lượng (quantity_movements — bao gồm cả dòng đã xóa mềm để Main kiểm tra ai nhập/xuất/xóa)
        var qtyRows = Query(c, @"SELECT q.id, COALESCE(q.occurred_at,''), COALESCE(q.document_no,''), q.delta_qty,
                COALESCE(q.movement_type,''), COALESCE(w.name,'Kho'), COALESCE(l.name,'Vị trí'), COALESCE(q.note,''),
                COALESCE(u.username,''), COALESCE(u.display_name,''),
                COALESCE(q.deleted_at,''), COALESCE(du.username,''), COALESCE(du.display_name,''),
                CASE WHEN q.ref_type IN ('V7_ORDER','V7_ORDER_CANCEL','V7_CONSIGN_OUT','V7_CONSIGN_RETURN') AND q.ref_id IS NOT NULL
                     THEN COALESCE((SELECT o.code FROM v7_orders o WHERE o.id=q.ref_id LIMIT 1), '')
                     ELSE '' END
            FROM quantity_movements q
            LEFT JOIN warehouses w ON w.id=q.warehouse_id
            LEFT JOIN warehouse_locations l ON l.id=q.location_id
            LEFT JOIN app_users u ON u.id=q.actor_user_id
            LEFT JOIN app_users du ON du.id=q.deleted_by
            WHERE q.product_id=$p
            ORDER BY q.id DESC LIMIT $lim",
            r => (Id: L(r, 0), Occ: S(r, 1), Doc: S(r, 2), Delta: L(r, 3), Type: S(r, 4), Wh: S(r, 5), Loc: S(r, 6),
                  Note: S(r, 7), User: S(r, 8), Name: S(r, 9), DelAt: S(r, 10), DelUser: S(r, 11), DelName: S(r, 12), OrdCode: S(r, 13)),
            ("$p", productId), ("$lim", Math.Clamp(limit, 20, 500)));

        foreach (var q in qtyRows)
        {
            var refLabel = string.IsNullOrWhiteSpace(q.OrdCode) ? q.Doc : $"{q.Doc} · Đơn {q.OrdCode}";
            var statusTag = string.IsNullOrWhiteSpace(q.DelAt) ? "" : $" [ĐÃ XÓA MỀM bởi {FormatActorForMainLog(q.DelUser, q.DelName)} lúc {VnDateTimeHelper.FormatDisplay(q.DelAt)}]";
            var det = $"SL: {(q.Delta > 0 ? "+" : "")}{q.Delta:N0} tại {q.Wh} / {q.Loc}"
                + (string.IsNullOrWhiteSpace(q.Note) ? "" : $" · Ghi chú: {q.Note}")
                + statusTag;
            items.Add(new ProductActionLogVm(
                q.Occ,
                FormatActorForMainLog(q.User, q.Name),
                "Sổ kho số lượng",
                VnLabels.QuantityMovementType(q.Type),
                refLabel,
                ScrubHiddenMainIdentifier(det)));
        }

        // 3. Phiếu nhập / xuất / ký gửi IMEI (inventory_transactions)
        var txRows = Query(c, @"SELECT tx.id, COALESCE(tx.occurred_at,''), COALESCE(tx.code,''), COALESCE(tx.movement_type,''),
                COALESCE(w.name,''), COALESCE(tx.notes,''), COALESCE(u.username,''), COALESCE(u.display_name,''),
                COUNT(tl.id), COALESCE(tx.deleted_at,'')
            FROM inventory_transaction_lines tl
            JOIN inventory_transactions tx ON tx.id=tl.transaction_id
            LEFT JOIN warehouses w ON w.id=tx.warehouse_id
            LEFT JOIN app_users u ON u.id=tx.actor_user_id
            WHERE tl.product_id=$p
            GROUP BY tx.id
            ORDER BY tx.id DESC LIMIT $lim",
            r => (Id: L(r, 0), Occ: S(r, 1), Code: S(r, 2), Type: S(r, 3), Wh: S(r, 4), Note: S(r, 5),
                  User: S(r, 6), Name: S(r, 7), Cnt: L(r, 8), DelAt: S(r, 9)),
            ("$p", productId), ("$lim", Math.Clamp(limit, 20, 500)));

        foreach (var tx in txRows)
        {
            var det = $"{tx.Cnt:N0} IMEI"
                + (string.IsNullOrWhiteSpace(tx.Wh) ? "" : $" · Kho: {tx.Wh}")
                + (string.IsNullOrWhiteSpace(tx.Note) ? "" : $" · {tx.Note}")
                + (string.IsNullOrWhiteSpace(tx.DelAt) ? "" : " [ĐÃ XÓA MỀM]");
            items.Add(new ProductActionLogVm(
                tx.Occ,
                FormatActorForMainLog(tx.User, tx.Name),
                "Phiếu kho IMEI",
                VnLabels.ImeiMovementType(tx.Type),
                tx.Code,
                ScrubHiddenMainIdentifier(det)));
        }

        // 4. Lịch sử sự kiện Đơn hàng liên quan (v7_order_events)
        var ordEvents = Query(c, @"SELECT e.id, COALESCE(e.created_at,''), COALESCE(o.code,''), COALESCE(o.status,''),
                COALESCE(e.event,''), COALESCE(u.username,''), COALESCE(u.display_name,'')
            FROM v7_order_events e
            JOIN v7_orders o ON o.id=e.order_id
            LEFT JOIN app_users u ON u.id=e.actor_id
            WHERE o.product_id=$p OR EXISTS (SELECT 1 FROM v7_order_lines l WHERE l.order_id=o.id AND l.product_id=$p)
            ORDER BY e.id DESC LIMIT $lim",
            r => (Id: L(r, 0), Occ: S(r, 1), Code: S(r, 2), St: S(r, 3), Ev: S(r, 4), User: S(r, 5), Name: S(r, 6)),
            ("$p", productId), ("$lim", Math.Clamp(limit, 20, 500)));

        foreach (var ev in ordEvents)
        {
            items.Add(new ProductActionLogVm(
                ev.Occ,
                FormatActorForMainLog(ev.User, ev.Name),
                "Đơn hàng",
                VnLabels.OrderStatus(ev.St),
                ev.Code,
                ScrubHiddenMainIdentifier(ev.Ev)));
        }

        // 5. Dấu vết thay đổi cấp độ dữ liệu (activity_events) trên products, quantity_movements, stock_units, bảng giá
        var pidPattern = $"\"product_id\":{productId}";
        var actEvents = Query(c, @"SELECT ae.id, COALESCE(ae.occurred_at,''), COALESCE(ae.table_name,''), COALESCE(ae.record_key,''),
                COALESCE(ae.operation,''), COALESCE(ae.actor_username,''), COALESCE(u.display_name,''),
                COALESCE(ae.before_json,''), COALESCE(ae.after_json,'')
            FROM activity_events ae
            LEFT JOIN app_users u ON u.id=ae.actor_user_id
            WHERE (ae.table_name='products' AND ae.record_key=$pkey)
               OR (ae.table_name IN ('quantity_movements','stock_units','v7_group_prices','v7_supplier_group_prices')
                   AND (ae.after_json LIKE $ppat OR ae.before_json LIKE $ppat))
            ORDER BY ae.id DESC LIMIT $lim",
            r => (Id: L(r, 0), Occ: S(r, 1), Tbl: S(r, 2), Key: S(r, 3), Op: S(r, 4), User: S(r, 5), Name: S(r, 6),
                  Before: S(r, 7), After: S(r, 8)),
            ("$pkey", productId.ToString(CultureInfo.InvariantCulture)),
            ("$ppat", $"%{pidPattern}%"),
            ("$lim", Math.Clamp(limit, 20, 500)));

        foreach (var ae in actEvents)
        {
            var diffText = SummarizeActivityJsonDiff(ae.Op, ae.Before, ae.After);
            items.Add(new ProductActionLogVm(
                ae.Occ,
                FormatActorForMainLog(ae.User, ae.Name),
                "Lưu vết DB (" + VnLabels.TableName(ae.Tbl) + ")",
                VnLabels.AuditAction(ae.Op),
                $"{ae.Tbl}#{ae.Key}",
                ScrubHiddenMainIdentifier(diffText)));
        }

        return items
            .OrderByDescending(x => VnDateTimeHelper.ParseDbTimestamp(x.OccurredAt) ?? DateTime.MinValue)
            .Take(Math.Clamp(limit, 20, 500))
            .ToList();
    }

    private static string SummarizeActivityJsonDiff(string op, string beforeJson, string afterJson)
    {
        try
        {
            var watchKeys = new[] { "sku", "name", "imei", "status", "delta_qty", "movement_type", "warehouse_id", "location_id", "standard_price_vnd", "renewal_fee_vnd", "unit_price_vnd", "unit_cost_vnd", "note", "notes", "is_active", "deleted_at" };
            if (string.Equals(op, "UPDATE", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(beforeJson) && !string.IsNullOrWhiteSpace(afterJson))
            {
                using var bDoc = JsonDocument.Parse(beforeJson);
                using var aDoc = JsonDocument.Parse(afterJson);
                var diffs = new List<string>();
                foreach (var k in watchKeys)
                {
                    var hasB = bDoc.RootElement.TryGetProperty(k, out var bVal);
                    var hasA = aDoc.RootElement.TryGetProperty(k, out var aVal);
                    if (!hasB && !hasA) continue;
                    var bs = hasB ? bVal.ToString() : "∅";
                    var asStr = hasA ? aVal.ToString() : "∅";
                    if (!string.Equals(bs, asStr, StringComparison.Ordinal))
                        diffs.Add($"{VnLabels.FieldName(k)}: {(string.IsNullOrEmpty(bs) ? "∅" : bs)} → {(string.IsNullOrEmpty(asStr) ? "∅" : asStr)}");
                }
                if (diffs.Count > 0) return string.Join(" · ", diffs);
            }
            var targetJson = !string.IsNullOrWhiteSpace(afterJson) ? afterJson : beforeJson;
            if (!string.IsNullOrWhiteSpace(targetJson))
            {
                using var doc = JsonDocument.Parse(targetJson);
                var parts = new List<string>();
                foreach (var k in watchKeys)
                {
                    if (doc.RootElement.TryGetProperty(k, out var val))
                    {
                        var vs = val.ToString();
                        if (!string.IsNullOrWhiteSpace(vs))
                            parts.Add($"{VnLabels.FieldName(k)}: {vs}");
                    }
                }
                if (parts.Count > 0) return string.Join(" · ", parts.Take(6));
            }
        }
        catch
        {
            // Bỏ qua lỗi parse JSON nếu có bản ghi phi chuẩn
        }
        return op;
    }

    private static long LookupProductUnitCostTx(SqliteConnection c, SqliteTransaction? t, long productId)
    {
        if (productId <= 0) return 0;
        return N(c, t, @"SELECT COALESCE(
            NULLIF(p.base_cost_vnd, 0),
            (SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp
             WHERE gp.product_id = p.id AND gp.deleted_at IS NULL AND gp.unit_cost_vnd > 0
             ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1),
            0)
            FROM products p WHERE p.id = $p", ("$p", productId));
    }

    public long SuggestProductUnitCost(long productId)
    {
        if (productId <= 0) return 0;
        using var c = Open();
        return LookupProductUnitCostTx(c, null, productId);
    }

    public bool CanWriteOffStockUser(long userId)
    {
        if (userId <= 0) return false;
        using var c = Open();
        return IsMainOrOwnerOrAdmin(c, null, userId)
            || CanManageInventoryStock(c, null, userId)
            || CanCancelFinancePayment(c, null, userId);
    }

    public List<SalesReturnVm> SalesReturnsForOrder(long orderId)
    {
        if (orderId <= 0) return [];
        using var c = Open();
        return Query(c, @"
            SELECT sr.id,
                   sr.return_code,
                   sr.order_id,
                   COALESCE(o.code, ''),
                   sr.order_line_id,
                   sr.customer_id,
                   COALESCE(cu.name, ''),
                   sr.product_id,
                   COALESCE(p.sku, ''),
                   COALESCE(p.name, ''),
                   sr.warehouse_id,
                   COALESCE(w.name, ''),
                   COALESCE(sr.imei, ''),
                   sr.quantity,
                   sr.unit_sale_price_vnd,
                   sr.return_amount_vnd,
                   sr.unit_cost_vnd,
                   sr.return_cogs_vnd,
                   sr.return_fee_vnd,
                   COALESCE(sr.restock_to_warehouse, 1),
                   COALESCE(sr.settlement_mode, 'DEBT_OFFSET'),
                   COALESCE(sr.refund_method, 'CASH'),
                   COALESCE(sr.reason, ''),
                   COALESCE(sr.returned_at, ''),
                   COALESCE(NULLIF(u.display_name,''), COALESCE(u.username,''), 'Hệ thống')
            FROM v7_sales_returns sr
            LEFT JOIN v7_orders o ON o.id = sr.order_id
            LEFT JOIN customers cu ON cu.id = sr.customer_id
            LEFT JOIN products p ON p.id = sr.product_id
            LEFT JOIN warehouses w ON w.id = sr.warehouse_id
            LEFT JOIN app_users u ON u.id = sr.created_by
            WHERE sr.order_id = $oid AND sr.deleted_at IS NULL
            ORDER BY sr.id DESC",
            r => new SalesReturnVm(
                Id: L(r, 0),
                ReturnCode: S(r, 1),
                OrderId: L(r, 2),
                OrderCode: S(r, 3),
                OrderLineId: L(r, 4),
                CustomerId: L(r, 5),
                CustomerName: S(r, 6),
                ProductId: L(r, 7),
                ProductSku: S(r, 8),
                ProductName: S(r, 9),
                WarehouseId: r.IsDBNull(10) ? null : L(r, 10),
                WarehouseName: S(r, 11),
                Imei: S(r, 12),
                Quantity: L(r, 13),
                UnitSalePriceVnd: L(r, 14),
                ReturnAmountVnd: L(r, 15),
                UnitCostVnd: L(r, 16),
                ReturnCogsVnd: L(r, 17),
                ReturnFeeVnd: L(r, 18),
                RestockToWarehouse: L(r, 19) == 1,
                SettlementMode: S(r, 20),
                RefundMethod: S(r, 21),
                Reason: S(r, 22),
                ReturnedAt: S(r, 23),
                CreatedByName: ScrubHiddenMainIdentifier(S(r, 24))),
            ("$oid", orderId));
    }

    public Dictionary<long, long> ReturnedQtyByOrderLine(long orderId)
    {
        var map = new Dictionary<long, long>();
        if (orderId <= 0) return map;
        using var c = Open();
        var rows = Query(c, @"
            SELECT order_line_id, COALESCE(SUM(quantity), 0)
            FROM v7_sales_returns
            WHERE order_id = $oid AND deleted_at IS NULL
            GROUP BY order_line_id",
            r => (LineId: L(r, 0), Qty: L(r, 1)),
            ("$oid", orderId));
        foreach (var row in rows)
            map[row.LineId] = row.Qty;
        return map;
    }

    public string CreateSalesReturn(
        long orderId,
        long orderLineId,
        long returnQty,
        long returnFeeVnd,
        bool restockToWarehouse,
        long? targetWarehouseId,
        string refundMethod,
        string? reason,
        long actorId = 0)
    {
        if (orderId <= 0 || orderLineId <= 0)
            throw new InvalidOperationException("Vui lòng chọn đơn hàng và dòng sản phẩm cần trả lại.");
        if (returnQty <= 0)
            throw new InvalidOperationException("Số lượng trả lại phải lớn hơn 0.");
        if (returnFeeVnd < 0)
            throw new InvalidOperationException("Phí trả hàng không được là số âm.");

        var cleanReason = string.IsNullOrWhiteSpace(reason) ? "Khách trả lại hàng đã bán" : reason.Trim();
        var effMethod = string.Equals(refundMethod, "BANK", StringComparison.OrdinalIgnoreCase) ? "BANK" : "CASH";
        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        if (effActor > 0) ActorId = effActor;
        using var scope = effActor > 0 ? AuditRuntime.As(effActor) : null;
        try
        {
            return Tx((c, t) =>
            {
                var canReturn = IsMainOrOwnerOrAdmin(c, t, effActor)
                    || CanCancelFinancePayment(c, t, effActor)
                    || HasSinglePermissionGrantDb(c, t, effActor, TNM.Management.Security.Permissions.OrdersAdjustCompleted);
                if (!canReturn)
                    throw new UnauthorizedAccessException("Tài khoản hiện tại không có quyền lập Phiếu trả lại hàng bán trên đơn đã hoàn thành (Chỉ dành cho Kế toán, Owner, Admin hoặc Role được chỉ định).");

                var ord = QueryTx(c, t, @"
                    SELECT o.id, o.code, COALESCE(o.order_kind,'INSTALL'), o.status, o.customer_id,
                           COALESCE(cu.name,''), COALESCE(o.warehouse_id, 0), COALESCE(o.deduct_stock, 1)
                    FROM v7_orders o
                    JOIN customers cu ON cu.id = o.customer_id
                    WHERE o.id = $oid AND o.deleted_at IS NULL",
                    r => (Id: L(r, 0), Code: S(r, 1), Kind: S(r, 2), Status: S(r, 3), CustId: L(r, 4),
                          CustName: S(r, 5), WhId: L(r, 6), DeductStock: L(r, 7) == 1),
                    ("$oid", orderId)).SingleOrDefault();

                if (ord.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy đơn hàng.");
                if (!string.Equals(ord.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Đơn hàng {ord.Code} chưa hoàn thành, vui lòng Hủy / Điều chỉnh trực tiếp trên đơn thay vì lập Phiếu trả lại hàng bán.");
                if (ord.Kind is not ("INSTALL" or "COMMERCIAL"))
                    throw new InvalidOperationException($"Phiếu trả lại hàng đã bán chỉ áp dụng cho Đơn lắp đặt (SO7) hoặc Đơn bán thương mại (TM7) đã hoàn thành.");

                var ln = QueryTx(c, t, @"
                    SELECT l.id, l.product_id, COALESCE(p.sku,''), COALESCE(p.name,''), COALESCE(p.is_serialized,0),
                           COALESCE(m.product_kind,'GOODS'), l.quantity, l.unit_price_vnd, COALESCE(l.unit_cost_snapshot_vnd,0),
                           COALESCE(l.stock_unit_id,0), COALESCE(l.imei,''), COALESCE(l.activation_id,0)
                    FROM v7_order_lines l
                    JOIN products p ON p.id = l.product_id
                    LEFT JOIN product_catalog_metadata m ON m.product_id = p.id
                    WHERE l.id = $lid AND l.order_id = $oid AND l.deleted_at IS NULL",
                    r => (Id: L(r, 0), ProdId: L(r, 1), Sku: S(r, 2), ProdName: S(r, 3), IsSerialized: L(r, 4) == 1,
                          Kind: S(r, 5), Qty: L(r, 6), UnitPrice: L(r, 7), UnitCost: L(r, 8),
                          StockUnitId: L(r, 9), Imei: S(r, 10), ActivationId: L(r, 11)),
                    ("$lid", orderLineId), ("$oid", orderId)).SingleOrDefault();

                if (ln.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy dòng sản phẩm trên đơn hàng.");

                var alreadyReturned = N(c, t, @"
                    SELECT COALESCE(SUM(quantity), 0)
                    FROM v7_sales_returns
                    WHERE order_line_id = $lid AND deleted_at IS NULL",
                    ("$lid", orderLineId));
                var remainingQty = Math.Max(0, ln.Qty - alreadyReturned);
                if (remainingQty <= 0)
                    throw new InvalidOperationException($"Dòng sản phẩm [{ln.Sku}] trên đơn {ord.Code} đã được trả lại toàn bộ ({alreadyReturned}/{ln.Qty}).");
                if (returnQty > remainingQty)
                    throw new InvalidOperationException($"Số lượng trả ({returnQty:N0}) vượt quá số lượng còn lại có thể trả ({remainingQty:N0}).");

                var unitSalePrice = Math.Max(0, ln.UnitPrice);
                var returnAmount = unitSalePrice * returnQty;
                if (returnFeeVnd > returnAmount)
                    throw new InvalidOperationException($"Phí trả hàng ({returnFeeVnd:N0} ₫) không được vượt quá giá trị hàng bán trả lại ({returnAmount:N0} ₫).");

                var unitCost = ln.UnitCost > 0 ? ln.UnitCost : LookupProductUnitCostTx(c, t, ln.ProdId);
                var isGoods = string.Equals(ln.Kind, "GOODS", StringComparison.OrdinalIgnoreCase);
                var doRestock = restockToWarehouse && isGoods;
                var returnCogs = doRestock ? unitCost * returnQty : 0L;

                long? effWhId = null;
                string effWhName = "";
                if (doRestock)
                {
                    var pickedWh = targetWarehouseId is > 0
                        ? targetWarehouseId.Value
                        : (ord.WhId > 0 ? ord.WhId : N(c, t, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 0)"));
                    if (pickedWh <= 0)
                        throw new InvalidOperationException("Vui lòng chọn Kho nhận lại hàng bán trả về.");
                    effWhName = QueryTx(c, t, "SELECT name FROM warehouses WHERE id=$w AND deleted_at IS NULL", r => S(r, 0), ("$w", pickedWh)).FirstOrDefault() ?? "";
                    if (string.IsNullOrWhiteSpace(effWhName))
                        throw new InvalidOperationException("Kho nhận lại hàng trả không hợp lệ.");
                    effWhId = pickedWh;
                }

                var nowVn = VnDateTimeHelper.NowVn.ToString("yyyy-MM-dd HH:mm:ss");
                var nextSeq = N(c, t, "SELECT COALESCE(MAX(id), 0) + 1 FROM v7_sales_returns");
                var returnCode = $"TH7-{nextSeq:000000}";
                while (N(c, t, "SELECT COUNT(*) FROM v7_sales_returns WHERE return_code = $rc", ("$rc", returnCode)) > 0)
                {
                    nextSeq++;
                    returnCode = $"TH7-{nextSeq:000000}";
                }

                // 1. Ngừng kích hoạt thiết bị trên /devices (nếu là thiết bị IMEI đã kích hoạt) để không tính gia hạn kỳ sau
                long? resolvedStockUnitId = ln.StockUnitId > 0 ? ln.StockUnitId : null;
                var cleanLineImei = (ln.Imei ?? "").Trim();
                if (resolvedStockUnitId is null && !string.IsNullOrWhiteSpace(cleanLineImei))
                {
                    var foundSu = N(c, t, "SELECT COALESCE((SELECT id FROM stock_units WHERE LOWER(imei)=LOWER($im) AND deleted_at IS NULL LIMIT 1), 0)", ("$im", cleanLineImei));
                    if (foundSu > 0) resolvedStockUnitId = foundSu;
                }

                if (ln.IsSerialized)
                {
                    long actId = 0;
                    if (ln.ActivationId > 0)
                        actId = N(c, t, "SELECT COALESCE((SELECT id FROM activations WHERE id=$aid AND deleted_at IS NULL), 0)", ("$aid", ln.ActivationId));
                    if (actId <= 0 && resolvedStockUnitId is > 0)
                        actId = N(c, t, "SELECT COALESCE((SELECT id FROM activations WHERE stock_unit_id=$sid AND deleted_at IS NULL ORDER BY id DESC LIMIT 1), 0)", ("$sid", resolvedStockUnitId.Value));
                    if (actId > 0)
                    {
                        Exec(c, t, @"UPDATE activations
                            SET deleted_at = $now,
                                deleted_by = $actor,
                                notes = TRIM(COALESCE(notes,'') || ' [Trả lại hàng bán ' || $rc || ': ' || $reason || ']')
                            WHERE id = $aid AND deleted_at IS NULL",
                            ("$now", nowVn), ("$actor", effActor > 0 ? effActor : null), ("$rc", returnCode), ("$reason", cleanReason), ("$aid", actId));
                    }
                }

                // 2. Nhập hoàn lại Kho khả dụng (nếu tích chọn Nhập lại kho)
                if (doRestock && effWhId is > 0)
                {
                    if (ln.IsSerialized)
                    {
                        if (resolvedStockUnitId is > 0)
                        {
                            var suImei = QueryTx(c, t, "SELECT imei FROM stock_units WHERE id=$id", r => S(r, 0), ("$id", resolvedStockUnitId.Value)).FirstOrDefault() ?? "";
                            if (suImei.StartsWith("CHO-NHAP-IMEI-", StringComparison.OrdinalIgnoreCase))
                            {
                                Exec(c, t, "UPDATE stock_units SET imei = imei || '#THDEL#' || id, deleted_at = $now, deleted_by = $actor WHERE id = $id AND deleted_at IS NULL",
                                    ("$now", nowVn), ("$actor", effActor > 0 ? effActor : null), ("$id", resolvedStockUnitId.Value));
                                if (ord.DeductStock)
                                {
                                    var restockSlotImei = $"KHO-{effWhId.Value}-HOAN-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
                                    Exec(c, t, @"INSERT INTO stock_units(product_id,imei,status,warehouse_id,notes,created_at,updated_at)
                                        VALUES($p,$im,'IN_STOCK',$wh,$note,$now,$now)",
                                        ("$p", ln.ProdId), ("$im", restockSlotImei), ("$wh", effWhId.Value),
                                        ("$note", $"Hoàn kho trả hàng {returnCode} từ đơn {ord.Code}"), ("$now", nowVn));
                                    resolvedStockUnitId = N(c, t, "SELECT last_insert_rowid()");
                                }
                            }
                            else
                            {
                                Exec(c, t, @"UPDATE stock_units
                                    SET status = 'IN_STOCK',
                                        warehouse_id = $wh,
                                        customer_id = NULL,
                                        employee_id = NULL,
                                        consigned_order_id = NULL,
                                        consigned_holder_type = '',
                                        consigned_supplier_id = NULL,
                                        consigned_holder_name = '',
                                        notes = TRIM(COALESCE(notes,'') || ' [Hoàn kho trả hàng ' || $rc || ']'),
                                        updated_at = $now
                                    WHERE id = $id",
                                    ("$wh", effWhId.Value), ("$rc", returnCode), ("$now", nowVn), ("$id", resolvedStockUnitId.Value));
                            }
                        }
                        else if (!string.IsNullOrWhiteSpace(cleanLineImei))
                        {
                            Exec(c, t, @"INSERT INTO stock_units(product_id,imei,status,warehouse_id,notes,created_at,updated_at)
                                VALUES($p,$im,'IN_STOCK',$wh,$note,$now,$now)",
                                ("$p", ln.ProdId), ("$im", cleanLineImei), ("$wh", effWhId.Value),
                                ("$note", $"Hoàn kho trả hàng {returnCode} từ đơn {ord.Code}"), ("$now", nowVn));
                            resolvedStockUnitId = N(c, t, "SELECT last_insert_rowid()");
                        }
                    }
                    else
                    {
                        var locId = N(c, t, @"SELECT COALESCE(
                            (SELECT id FROM warehouse_locations WHERE warehouse_id=$w AND code='MAIN' AND is_active=1 AND deleted_at IS NULL LIMIT 1),
                            (SELECT id FROM warehouse_locations WHERE warehouse_id=$w AND is_active=1 AND deleted_at IS NULL ORDER BY id LIMIT 1),
                            0)", ("$w", effWhId.Value));
                        if (locId <= 0)
                        {
                            Exec(c, t, "INSERT OR IGNORE INTO warehouse_locations(warehouse_id,code,name,is_active) VALUES($w,'MAIN','Vị trí chính',1)", ("$w", effWhId.Value));
                            locId = N(c, t, "SELECT id FROM warehouse_locations WHERE warehouse_id=$w AND code='MAIN' LIMIT 1", ("$w", effWhId.Value));
                        }
                        Exec(c, t, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,ref_type,ref_id,note,actor_user_id,occurred_at)
                            VALUES($doc,$p,$w,$loc,$qty,'RECEIVE','SALES_RETURN',$oid,$note,$actor,$now)",
                            ("$doc", returnCode), ("$p", ln.ProdId), ("$w", effWhId.Value), ("$loc", locId),
                            ("$qty", returnQty), ("$oid", ord.Id),
                            ("$note", $"Nhập hoàn kho hàng bán trả lại ({returnCode} · Đơn {ord.Code}): {cleanReason}"),
                            ("$actor", effActor > 0 ? effActor : null), ("$now", nowVn));
                    }
                }

                // 3. Cấn trừ công nợ Hóa đơn SALE của đơn hàng (nếu còn nợ) và/hoặc sinh Phiếu Chi hoàn tiền cho Khách (nếu đã thu tiền)
                var netCustomerCredit = Math.Max(0, returnAmount - returnFeeVnd);
                long? saleInvId = null;
                long invoiceOffsetDelta = 0;
                long refundVoucherVnd = 0;
                long? refundPayId = null;

                var saleInv = QueryTx(c, t, @"
                    SELECT id, invoice_no, amount_vnd, COALESCE(offset_vnd, 0), status
                    FROM invoices
                    WHERE v7_order_id = $oid AND invoice_type = 'SALE' AND deleted_at IS NULL AND status <> 'VOID'
                    ORDER BY id DESC LIMIT 1",
                    r => (Id: L(r, 0), No: S(r, 1), Total: L(r, 2), Offset: L(r, 3), Status: S(r, 4)),
                    ("$oid", ord.Id)).FirstOrDefault();

                if (saleInv.Id > 0)
                {
                    saleInvId = saleInv.Id;
                    var allocPaid = N(c, t, "SELECT COALESCE(SUM(allocated_vnd), 0) FROM payment_allocations WHERE invoice_id = $i AND deleted_at IS NULL", ("$i", saleInv.Id));
                    var effectivePaid = string.Equals(saleInv.Status, "PAID", StringComparison.OrdinalIgnoreCase)
                        ? saleInv.Total
                        : Math.Min(saleInv.Total, allocPaid + saleInv.Offset);
                    var unpaidBalance = Math.Max(0, saleInv.Total - effectivePaid);

                    invoiceOffsetDelta = Math.Min(netCustomerCredit, unpaidBalance);
                    refundVoucherVnd = Math.Max(0, netCustomerCredit - invoiceOffsetDelta);

                    if (invoiceOffsetDelta > 0)
                    {
                        var offsetNote = $"[Cấn trừ trả hàng {returnCode}: -{invoiceOffsetDelta:N0} ₫]";
                        Exec(c, t, @"UPDATE invoices
                            SET offset_vnd = COALESCE(offset_vnd, 0) + $delta,
                                notes = CASE WHEN COALESCE(TRIM(notes),'')='' THEN $n ELSE notes || ' · ' || $n END
                            WHERE id = $i",
                            ("$delta", invoiceOffsetDelta), ("$n", offsetNote), ("$i", saleInv.Id));
                        RecalculateInvoiceSettlementStatus(c, t, saleInv.Id);
                    }
                }
                else
                {
                    refundVoucherVnd = netCustomerCredit;
                }

                if (refundVoucherVnd > 0)
                {
                    var pcNo = "PC-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                    var refundCatId = N(c, t, @"SELECT COALESCE(
                        (SELECT id FROM expense_categories WHERE code='CHI_KH_HOAN_TIEN' AND deleted_at IS NULL LIMIT 1),
                        (SELECT id FROM expense_categories WHERE direction='OUT' AND deleted_at IS NULL ORDER BY id LIMIT 1),
                        0)");
                    var feePart = returnFeeVnd > 0 ? $" (Giá trị trả: {returnAmount:N0} ₫ - Phí trả hàng: {returnFeeVnd:N0} ₫)" : "";
                    var pcNote = $"Hoàn tiền hàng bán trả lại {returnCode} (Đơn {ord.Code} · [{ln.Sku}] × {returnQty:N0}){feePart}: {cleanReason}";
                    Exec(c, t, @"INSERT INTO payments(
                            payment_no,direction,paid_at,method,amount_vnd,notes,
                            expense_category_id,customer_id,v7_order_id,payee_name,reference_doc)
                        VALUES($no,'OUT',$now,$m,$amt,$notes,$cat,$cust,$ord,$payee,$ref)",
                        ("$no", pcNo), ("$now", nowVn), ("$m", effMethod), ("$amt", refundVoucherVnd), ("$notes", pcNote),
                        ("$cat", refundCatId > 0 ? refundCatId : null), ("$cust", ord.CustId), ("$ord", ord.Id),
                        ("$payee", ord.CustName), ("$ref", returnCode));
                    refundPayId = N(c, t, "SELECT last_insert_rowid()");
                }

                var settlementMode = (invoiceOffsetDelta > 0 && refundVoucherVnd > 0)
                    ? "MIXED"
                    : (refundVoucherVnd > 0 ? "CASH_REFUND" : "DEBT_OFFSET");

                Exec(c, t, @"INSERT INTO v7_sales_returns(
                        return_code,order_id,order_line_id,customer_id,product_id,warehouse_id,stock_unit_id,imei,
                        quantity,unit_sale_price_vnd,return_amount_vnd,unit_cost_vnd,return_cogs_vnd,return_fee_vnd,
                        restock_to_warehouse,settlement_mode,refund_method,refund_payment_id,fee_payment_id,
                        invoice_id,invoice_offset_delta_vnd,reason,returned_at,created_at,created_by)
                    VALUES(
                        $rc,$oid,$lid,$cid,$pid,$wh,$su,$imei,
                        $qty,$uprice,$ramt,$ucost,$rcogs,$rfee,
                        $restock,$smode,$rmethod,$rpay,NULL,
                        $inv,$ioff,$reason,$now,$now,$actor)",
                    ("$rc", returnCode), ("$oid", ord.Id), ("$lid", ln.Id), ("$cid", ord.CustId), ("$pid", ln.ProdId),
                    ("$wh", effWhId), ("$su", resolvedStockUnitId), ("$imei", cleanLineImei),
                    ("$qty", returnQty), ("$uprice", unitSalePrice), ("$ramt", returnAmount),
                    ("$ucost", unitCost), ("$rcogs", returnCogs), ("$rfee", returnFeeVnd),
                    ("$restock", doRestock ? 1 : 0), ("$smode", settlementMode), ("$rmethod", effMethod),
                    ("$rpay", refundPayId), ("$inv", saleInvId), ("$ioff", invoiceOffsetDelta),
                    ("$reason", cleanReason), ("$now", nowVn), ("$actor", effActor > 0 ? effActor : null));

                Log(c, t, "CREATE_SALES_RETURN", "ORDER", ord.Id,
                    $"Lập Phiếu trả lại hàng bán {returnCode} trên đơn {ord.Code}: [{ln.Sku}] × {returnQty:N0} · Giảm trừ DT (2.2): {returnAmount:N0} ₫ · Phí trả hàng (8.1): {returnFeeVnd:N0} ₫ · Cấn trừ nợ: {invoiceOffsetDelta:N0} ₫ · Hoàn tiền: {refundVoucherVnd:N0} ₫");

                var settleDesc = new List<string>();
                if (doRestock && !string.IsNullOrWhiteSpace(effWhName))
                    settleDesc.Add($"Đã hoàn kho {effWhName} (giảm giá vốn {returnCogs:N0} ₫)");
                if (invoiceOffsetDelta > 0)
                    settleDesc.Add($"Cấn trừ công nợ KH -{invoiceOffsetDelta:N0} ₫");
                if (refundVoucherVnd > 0)
                    settleDesc.Add($"Sinh phiếu chi hoàn tiền KH {refundVoucherVnd:N0} ₫ ({(effMethod == "BANK" ? "CK" : "TM")})");
                if (returnFeeVnd > 0)
                    settleDesc.Add($"Ghi nhận Phí trả hàng +{returnFeeVnd:N0} ₫");

                return $"Đã lập Phiếu trả lại hàng bán {returnCode} cho đơn {ord.Code} ([{ln.Sku}] × {returnQty:N0} · Giá trị trả: {returnAmount:N0} ₫" +
                       (settleDesc.Count > 0 ? " · " + string.Join(" · ", settleDesc) : "") + ").";
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public List<StockWriteOffVm> StockWriteOffs(int limit = 200)
    {
        using var c = Open();
        return Query(c, @"
            SELECT sw.id,
                   sw.writeoff_code,
                   sw.warehouse_id,
                   COALESCE(w.name, 'Kho hàng'),
                   sw.product_id,
                   COALESCE(p.sku, ''),
                   COALESCE(p.name, ''),
                   COALESCE(sw.is_serialized, 0),
                   COALESCE(sw.imei, ''),
                   sw.quantity,
                   sw.unit_cost_vnd,
                   sw.total_cost_vnd,
                   COALESCE(sw.source_type, 'MANUAL_SCRAP'),
                   sw.stock_count_id,
                   COALESCE(sw.reason, ''),
                   COALESCE(sw.occurred_at, ''),
                   COALESCE(NULLIF(u.display_name,''), COALESCE(u.username,''), 'Hệ thống')
            FROM stock_writeoffs sw
            LEFT JOIN warehouses w ON w.id = sw.warehouse_id
            LEFT JOIN products p ON p.id = sw.product_id
            LEFT JOIN app_users u ON u.id = sw.created_by
            WHERE sw.deleted_at IS NULL
            ORDER BY sw.id DESC
            LIMIT $lim",
            r => new StockWriteOffVm(
                Id: L(r, 0),
                WriteOffCode: S(r, 1),
                WarehouseId: L(r, 2),
                WarehouseName: S(r, 3),
                ProductId: L(r, 4),
                ProductSku: S(r, 5),
                ProductName: S(r, 6),
                IsSerialized: L(r, 7) == 1,
                Imei: S(r, 8),
                Quantity: L(r, 9),
                UnitCostVnd: L(r, 10),
                TotalCostVnd: L(r, 11),
                SourceType: S(r, 12),
                StockCountId: r.IsDBNull(13) ? null : L(r, 13),
                Reason: S(r, 14),
                OccurredAt: S(r, 15),
                CreatedByName: ScrubHiddenMainIdentifier(S(r, 16))),
            ("$lim", Math.Clamp(limit, 10, 1000)));
    }

    public string CreateStockWriteOff(
        long warehouseId,
        long productId,
        IReadOnlyList<long>? stockUnitIds,
        long quantity,
        long? customUnitCostVnd,
        string? reason,
        long actorId = 0)
    {
        if (warehouseId <= 0)
            throw new InvalidOperationException("Vui lòng chọn Kho xuất hủy.");
        if (productId <= 0)
            throw new InvalidOperationException("Vui lòng chọn Sản phẩm cần xuất hủy.");
        var cleanReason = (reason ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanReason))
            throw new InvalidOperationException("Vui lòng nhập lý do xuất hủy hàng hóa (hư hỏng, lỗi kỹ thuật, thanh lý hủy...) để lưu chứng từ.");

        var effActor = actorId > 0 ? actorId : ActorId;
        var prevActor = ActorId;
        if (effActor > 0) ActorId = effActor;
        using var scope = effActor > 0 ? AuditRuntime.As(effActor) : null;
        try
        {
            return Tx((c, t) =>
            {
                var highPriv = IsMainOrOwnerOrAdmin(c, t, effActor);
                var canWriteOff = highPriv
                    || CanManageInventoryStock(c, t, effActor)
                    || CanCancelFinancePayment(c, t, effActor);
                if (!canWriteOff)
                    throw new UnauthorizedAccessException("Tài khoản không có quyền lập Phiếu xuất hủy hàng hóa (Chỉ dành cho Quản lý, Kế toán, Owner, Admin).");

                RequireWarehouseAccessForManager(c, t, effActor, warehouseId, highPriv);

                var whName = QueryTx(c, t, "SELECT name FROM warehouses WHERE id=$w AND deleted_at IS NULL", r => S(r, 0), ("$w", warehouseId)).FirstOrDefault() ?? "";
                if (string.IsNullOrWhiteSpace(whName))
                    throw new InvalidOperationException("Không tìm thấy Kho xuất hủy đã chọn.");

                var prod = QueryTx(c, t, @"
                    SELECT p.id, p.sku, p.name, p.is_serialized, COALESCE(m.product_kind,'GOODS')
                    FROM products p
                    LEFT JOIN product_catalog_metadata m ON m.product_id = p.id
                    WHERE p.id = $p AND p.deleted_at IS NULL",
                    r => (Id: L(r, 0), Sku: S(r, 1), Name: S(r, 2), IsSerialized: L(r, 3) == 1, Kind: S(r, 4)),
                    ("$p", productId)).SingleOrDefault();

                if (prod.Id == 0)
                    throw new InvalidOperationException("Không tìm thấy sản phẩm.");
                if (!string.Equals(prod.Kind, "GOODS", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Chỉ áp dụng Xuất hủy kho cho mặt hàng vật lý (Hàng hóa / Thiết bị).");

                var unitCost = customUnitCostVnd is >= 0
                    ? customUnitCostVnd.Value
                    : LookupProductUnitCostTx(c, t, prod.Id);

                var nowVn = VnDateTimeHelper.NowVn.ToString("yyyy-MM-dd HH:mm:ss");
                var nextSeq = N(c, t, "SELECT COALESCE(MAX(id), 0) + 1 FROM stock_writeoffs");
                var writeOffCode = $"XH7-{nextSeq:000000}";
                while (N(c, t, "SELECT COUNT(*) FROM stock_writeoffs WHERE writeoff_code = $wc", ("$wc", writeOffCode)) > 0)
                {
                    nextSeq++;
                    writeOffCode = $"XH7-{nextSeq:000000}";
                }

                long effQty;
                long? singleSuId = null;
                string imeiSummary = "";

                if (prod.IsSerialized)
                {
                    var pickedIds = (stockUnitIds ?? []).Where(x => x > 0).Distinct().ToList();
                    if (pickedIds.Count == 0)
                        throw new InvalidOperationException("Vui lòng tích chọn ít nhất 1 mã IMEI đang Tồn trong kho để xuất hủy.");

                    var pickedUnits = new List<(long Id, string Imei)>();
                    foreach (var sid in pickedIds)
                    {
                        var su = QueryTx(c, t, @"
                            SELECT id, imei, status, COALESCE(warehouse_id, 0)
                            FROM stock_units
                            WHERE id = $id AND product_id = $p AND deleted_at IS NULL",
                            r => (Id: L(r, 0), Imei: S(r, 1), Status: S(r, 2), WhId: L(r, 3)),
                            ("$id", sid), ("$p", prod.Id)).SingleOrDefault();
                        if (su.Id == 0)
                            throw new InvalidOperationException($"Không tìm thấy thiết bị IMEI #{sid} trong kho.");
                        if (su.Status != "IN_STOCK" || su.WhId != warehouseId)
                            throw new InvalidOperationException($"Thiết bị IMEI {su.Imei} không ở trạng thái Tồn khả dụng tại {whName}.");
                        pickedUnits.Add((su.Id, su.Imei));
                    }

                    foreach (var u in pickedUnits)
                    {
                        Exec(c, t, @"UPDATE stock_units
                            SET imei = imei || '#XHDEL#' || id,
                                notes = TRIM(COALESCE(notes,'') || ' [Xuất hủy ' || $wc || ': ' || $reason || ']'),
                                deleted_at = $now,
                                deleted_by = $actor
                            WHERE id = $id AND deleted_at IS NULL",
                            ("$wc", writeOffCode), ("$reason", cleanReason), ("$now", nowVn),
                            ("$actor", effActor > 0 ? effActor : null), ("$id", u.Id));
                    }

                    effQty = pickedUnits.Count;
                    singleSuId = pickedUnits.Count == 1 ? pickedUnits[0].Id : null;
                    imeiSummary = string.Join(", ", pickedUnits.Select(x => x.Imei));
                }
                else
                {
                    if (quantity <= 0)
                        throw new InvalidOperationException("Số lượng xuất hủy phải lớn hơn 0.");

                    var locBalances = QueryTx(c, t, @"
                        SELECT location_id, COALESCE(SUM(delta_qty), 0) AS bal
                        FROM quantity_movements
                        WHERE product_id = $p AND warehouse_id = $w AND deleted_at IS NULL
                        GROUP BY location_id
                        HAVING COALESCE(SUM(delta_qty), 0) > 0
                        ORDER BY bal DESC, location_id ASC",
                        r => (LocId: L(r, 0), Bal: L(r, 1)),
                        ("$p", prod.Id), ("$w", warehouseId));

                    var totalAvail = locBalances.Sum(x => x.Bal);
                    if (totalAvail < quantity)
                        throw new InvalidOperationException($"Tồn kho khả dụng của [{prod.Sku}] tại {whName} chỉ còn {totalAvail:N0}, không đủ để xuất hủy {quantity:N0}.");

                    var remToDeduct = quantity;
                    var partIdx = 0;
                    foreach (var lb in locBalances)
                    {
                        if (remToDeduct <= 0) break;
                        var deductHere = Math.Min(remToDeduct, lb.Bal);
                        partIdx++;
                        var docNo = partIdx == 1 ? writeOffCode : $"{writeOffCode}-P{partIdx}";
                        Exec(c, t, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,ref_type,ref_id,note,actor_user_id,occurred_at)
                            VALUES($doc,$p,$w,$loc,$d,'ISSUE','WRITEOFF',NULL,$note,$actor,$now)",
                            ("$doc", docNo), ("$p", prod.Id), ("$w", warehouseId), ("$loc", lb.LocId),
                            ("$d", -deductHere),
                            ("$note", $"Phiếu xuất hủy hàng hóa {writeOffCode}: {cleanReason}"),
                            ("$actor", effActor > 0 ? effActor : null), ("$now", nowVn));
                        remToDeduct -= deductHere;
                    }

                    effQty = quantity;
                }

                var totalCost = effQty * unitCost;
                Exec(c, t, @"INSERT INTO stock_writeoffs(
                        writeoff_code,warehouse_id,product_id,is_serialized,stock_unit_id,imei,
                        quantity,unit_cost_vnd,total_cost_vnd,source_type,stock_count_id,reason,
                        occurred_at,created_at,created_by)
                    VALUES(
                        $wc,$w,$p,$ser,$su,$imei,
                        $qty,$ucost,$tcost,'MANUAL_SCRAP',NULL,$reason,
                        $now,$now,$actor)",
                    ("$wc", writeOffCode), ("$w", warehouseId), ("$p", prod.Id),
                    ("$ser", prod.IsSerialized ? 1 : 0), ("$su", singleSuId), ("$imei", imeiSummary),
                    ("$qty", effQty), ("$ucost", unitCost), ("$tcost", totalCost),
                    ("$reason", cleanReason), ("$now", nowVn), ("$actor", effActor > 0 ? effActor : null));

                Log(c, t, "CREATE_STOCK_WRITEOFF", "PRODUCT", prod.Id,
                    $"Lập Phiếu xuất hủy hàng hóa {writeOffCode} tại {whName}: [{prod.Sku}] {prod.Name} × {effQty:N0} × {unitCost:N0} ₫ = {totalCost:N0} ₫ · Lý do: {cleanReason}");

                return $"Đã lập Phiếu xuất hủy {writeOffCode}: trừ kho {effQty:N0} [{prod.Sku}] tại {whName} và kết chuyển {totalCost:N0} ₫ vào chỉ tiêu Xuất hủy hàng hóa trên Báo cáo tài chính.";
            });
        }
        finally
        {
            ActorId = prevActor;
        }
    }

    public SupplierLedgerDetailVm? GetSupplierReportLedger(long supplierId)
    {
        if (supplierId <= 0) return null;
        using var c = Open();

        var sup = Query(c, @"
            SELECT s.id,
                   COALESCE(s.code, ''),
                   COALESCE(s.name, ''),
                   COALESCE(sg.name, 'Nhóm NCC Mặc định'),
                   COALESCE(s.phone, ''),
                   COALESCE(s.tax_code, ''),
                   COALESCE(s.address, ''),
                   COALESCE(s.bank_name, ''),
                   COALESCE(s.bank_account_holder, ''),
                   COALESCE(s.bank_account_number, '')
            FROM suppliers s
            LEFT JOIN supplier_groups sg ON sg.id = s.group_id
            WHERE s.id = $sid AND s.deleted_at IS NULL",
            r => (
                Id: L(r, 0),
                Code: S(r, 1),
                Name: S(r, 2),
                GroupName: S(r, 3),
                Phone: S(r, 4),
                TaxCode: S(r, 5),
                Address: S(r, 6),
                BankName: S(r, 7),
                BankHolder: S(r, 8),
                BankNumber: S(r, 9)
            ),
            ("$sid", supplierId)).FirstOrDefault();

        if (sup.Id == 0) return null;

        static (string PeriodKey, string PeriodLabel, string DisplayDt) ResolvePeriodAndDisplay(string? rawDt)
        {
            var dt = VnDateTimeHelper.ParseDbTimestamp(rawDt, false);
            if (dt.HasValue)
            {
                return (
                    $"{dt.Value.Year:0000}-{dt.Value.Month:00}",
                    $"Tháng {dt.Value.Month:00}/{dt.Value.Year}",
                    VnDateTimeHelper.FormatDisplay(rawDt, false)
                );
            }
            var s = (rawDt ?? "").Trim();
            if (s.Length >= 7 && s[4] == '-'
                && int.TryParse(s[..4], out var y)
                && int.TryParse(s.Substring(5, 2), out var m)
                && y is >= 2000 and <= 2100
                && m is >= 1 and <= 12)
            {
                return ($"{y:0000}-{m:00}", $"Tháng {m:00}/{y}", VnDateTimeHelper.FormatDisplay(s, false));
            }
            var today = VnDateTimeHelper.TodayVn;
            return ($"{today.Year:0000}-{today.Month:00}", $"Tháng {today.Month:00}/{today.Year}", string.IsNullOrWhiteSpace(s) ? "—" : s);
        }

        static (string KindCode, string KindLabel) ClassifySupplierPayableKind(string invoiceNo)
        {
            var no = (invoiceNo ?? "").Trim().ToUpperInvariant();
            if (no.StartsWith("NK-NCC", StringComparison.Ordinal) && no.Contains("-T", StringComparison.Ordinal))
                return ("OPENING", "Công nợ đầu kỳ / Chốt kỳ trước");
            if (no.StartsWith("GNCC-", StringComparison.Ordinal))
                return ("RENEWAL_NCC", "Phí gia hạn dịch vụ trả NCC");
            if (no.StartsWith("LNCC-", StringComparison.Ordinal))
                return ("PARTNER_INSTALL", "Thiết bị Hãng / NCC đi lắp");
            return ("PURCHASE", "Nhập kho thiết bị & hàng hóa");
        }

        // 1. Nạp toàn bộ chứng từ Phải trả Nhà cung cấp (PURCHASE / SUPPLIER)
        var rawInvs = Query(c, @"
            SELECT i.id,
                   i.invoice_no,
                   CASE
                     WHEN length(trim(COALESCE(i.issued_at,''))) > 10 THEN replace(substr(trim(i.issued_at),1,19),'T',' ')
                     WHEN i.created_at IS NOT NULL AND substr(datetime(replace(substr(i.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(i.issued_at)
                       THEN datetime(replace(substr(i.created_at,1,19),'T',' '),'+7 hours')
                     ELSE trim(COALESCE(NULLIF(i.issued_at,''), substr(COALESCE(i.created_at,''),1,10))) || ' 00:00:00'
                   END AS resolved_issued_at,
                   COALESCE(i.due_at, ''),
                   COALESCE(o.code, ''),
                   i.amount_vnd,
                   COALESCE(i.offset_vnd, 0),
                   COALESCE((SELECT SUM(pa.allocated_vnd) FROM payment_allocations pa WHERE pa.invoice_id = i.id AND pa.deleted_at IS NULL), 0) AS alloc_paid,
                   i.status,
                   COALESCE(i.is_locked, 0),
                   COALESCE(i.notes, '')
            FROM invoices i
            LEFT JOIN v7_orders o ON o.id = i.v7_order_id
            WHERE i.deleted_at IS NULL
              AND i.status <> 'VOID'
              AND i.invoice_type IN ('PURCHASE', 'SUPPLIER')
              AND (
                  i.supplier_id = $sid
                  OR (i.supplier_id IS NULL AND (
                      LOWER(COALESCE(i.notes,'')) LIKE '%' || LOWER($sname) || '%'
                      OR ($scode <> '' AND LOWER(COALESCE(i.notes,'')) LIKE '%' || LOWER($scode) || '%')
                  ))
              )
            ORDER BY resolved_issued_at DESC, i.id DESC",
            r => (
                Id: L(r, 0),
                No: S(r, 1),
                IssuedAt: S(r, 2),
                DueAt: S(r, 3),
                OrderCode: S(r, 4),
                Total: Math.Max(0, L(r, 5)),
                Offset: Math.Max(0, L(r, 6)),
                AllocPaid: Math.Max(0, L(r, 7)),
                Status: S(r, 8),
                IsLocked: L(r, 9) == 1,
                Notes: S(r, 10)
            ),
            ("$sid", sup.Id), ("$sname", sup.Name), ("$scode", sup.Code));

        var invIds = rawInvs.Select(x => x.Id).ToHashSet();

        // 2. Nạp dòng chi tiết sản phẩm (invoice_lines) của các chứng từ NCC này
        var linesByInv = new Dictionary<long, List<InvoiceLineVm>>();
        if (invIds.Count > 0)
        {
            var idCsv = string.Join(",", invIds);
            var rawLines = Query(c, $@"
                SELECT il.id, il.invoice_id, COALESCE(il.description,''), COALESCE(p.sku,''), il.quantity, il.unit_price_vnd
                FROM invoice_lines il
                LEFT JOIN products p ON p.id = il.product_id
                WHERE il.deleted_at IS NULL AND il.invoice_id IN ({idCsv})
                ORDER BY il.invoice_id, il.id",
                r => new InvoiceLineVm(L(r, 0), L(r, 1), S(r, 2), S(r, 3), L(r, 4), L(r, 5)));
            foreach (var ln in rawLines)
            {
                if (!linesByInv.TryGetValue(ln.InvoiceId, out var list))
                {
                    list = [];
                    linesByInv[ln.InvoiceId] = list;
                }
                list.Add(ln);
            }
        }

        // 3. Nạp toàn bộ khoản thanh toán phân bổ (payment_allocations) gắn với các chứng từ NCC này
        var allocsByInv = new Dictionary<long, List<SupplierPayableAllocationVm>>();
        if (invIds.Count > 0)
        {
            var idCsv = string.Join(",", invIds);
            var rawAllocs = Query(c, $@"
                SELECT pa.invoice_id,
                       p.id,
                       p.payment_no,
                       CASE
                         WHEN length(trim(COALESCE(p.paid_at,''))) > 10 THEN replace(substr(trim(p.paid_at),1,19),'T',' ')
                         WHEN p.created_at IS NOT NULL AND substr(datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(p.paid_at)
                           THEN datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours')
                         ELSE trim(COALESCE(NULLIF(p.paid_at,''), substr(COALESCE(p.created_at,''),1,10))) || ' 00:00:00'
                       END AS resolved_paid_at,
                       p.method,
                       pa.allocated_vnd,
                       COALESCE(ec.name, 'Chi trả tiền hàng Nhà cung cấp'),
                       COALESCE(p.notes, '')
                FROM payment_allocations pa
                JOIN payments p ON p.id = pa.payment_id AND p.deleted_at IS NULL
                LEFT JOIN expense_categories ec ON ec.id = p.expense_category_id
                WHERE pa.deleted_at IS NULL AND pa.invoice_id IN ({idCsv})
                ORDER BY resolved_paid_at ASC, pa.id ASC",
                r => (
                    InvId: L(r, 0),
                    PayId: L(r, 1),
                    PayNo: S(r, 2),
                    PaidAt: S(r, 3),
                    Method: S(r, 4),
                    Amt: Math.Max(0, L(r, 5)),
                    CatName: S(r, 6),
                    Notes: S(r, 7)
                ));

            foreach (var al in rawAllocs)
            {
                if (!allocsByInv.TryGetValue(al.InvId, out var list))
                {
                    list = [];
                    allocsByInv[al.InvId] = list;
                }
                var (pKey, pLbl, pDisp) = ResolvePeriodAndDisplay(al.PaidAt);
                list.Add(new SupplierPayableAllocationVm(
                    PaymentId: al.PayId,
                    PaymentNo: al.PayNo,
                    PaidAt: al.PaidAt,
                    PaidAtDisplay: pDisp,
                    PaidPeriodKey: pKey,
                    PaidPeriodLabel: pLbl,
                    Method: al.Method,
                    MethodLabel: al.Method == "CASH" ? "Tiền mặt" : "Ngân hàng",
                    AmountVnd: al.Amt,
                    CategoryName: al.CatName,
                    Notes: al.Notes,
                    ItemKind: "ALLOCATION"));
            }
        }

        // 4. Dựng danh sách Chứng từ Phải trả & danh sách Bút toán Đã chi trả công nợ
        var allPayables = new List<SupplierPayableDocVm>(rawInvs.Count);
        var allPayments = new List<SupplierPaymentEntryVm>();

        long paidCash = 0, paidBank = 0, paidOffsetOrSettle = 0;

        foreach (var inv in rawInvs)
        {
            var (invPKey, invPLbl, invDispDt) = ResolvePeriodAndDisplay(inv.IssuedAt);
            var (kindCode, kindLabel) = ClassifySupplierPayableKind(inv.No);
            var invLines = linesByInv.TryGetValue(inv.Id, out var lns) ? lns : [];
            var settlements = allocsByInv.TryGetValue(inv.Id, out var als) ? new List<SupplierPayableAllocationVm>(als) : [];

            var effectivePaid = string.Equals(inv.Status, "PAID", StringComparison.OrdinalIgnoreCase)
                ? inv.Total
                : Math.Min(inv.Total, inv.AllocPaid + inv.Offset);
            var balance = Math.Max(0, inv.Total - effectivePaid);

            foreach (var al in settlements)
            {
                if (al.Method == "CASH") paidCash += al.AmountVnd;
                else paidBank += al.AmountVnd;

                allPayments.Add(new SupplierPaymentEntryVm(
                    PaymentId: al.PaymentId,
                    PaymentNo: al.PaymentNo,
                    PaidAt: al.PaidAt,
                    PaidAtDisplay: al.PaidAtDisplay,
                    PeriodKey: al.PaidPeriodKey,
                    PeriodLabel: al.PaidPeriodLabel,
                    Method: al.Method,
                    MethodLabel: al.MethodLabel,
                    AmountVnd: al.AmountVnd,
                    PaymentSourceKind: "ALLOCATION",
                    ForInvoiceId: inv.Id,
                    ForInvoiceNo: inv.No,
                    ForInvoicePeriodLabel: invPLbl,
                    ForPayableKindLabel: kindLabel,
                    CategoryName: al.CategoryName,
                    Notes: al.Notes));
            }

            if (inv.Offset > 0)
            {
                paidOffsetOrSettle += inv.Offset;
                settlements.Add(new SupplierPayableAllocationVm(
                    0, "CẤN TRỪ", inv.IssuedAt, invDispDt, invPKey, invPLbl,
                    "OFFSET", "Cấn trừ trực tiếp", inv.Offset, "Cấn trừ công nợ trực tiếp", inv.Notes, "OFFSET"));
                allPayments.Add(new SupplierPaymentEntryVm(
                    0, "CẤN TRỪ", inv.IssuedAt, invDispDt, invPKey, invPLbl,
                    "OFFSET", "Cấn trừ trực tiếp", inv.Offset, "OFFSET",
                    inv.Id, inv.No, invPLbl, kindLabel, "Cấn trừ trực tiếp trên chứng từ", inv.Notes));
            }

            var zeroSettled = string.Equals(inv.Status, "PAID", StringComparison.OrdinalIgnoreCase)
                ? Math.Max(0, inv.Total - inv.AllocPaid - inv.Offset)
                : 0L;
            if (zeroSettled > 0)
            {
                paidOffsetOrSettle += zeroSettled;
                settlements.Add(new SupplierPayableAllocationVm(
                    0, "CHỐT = 0", inv.IssuedAt, invDispDt, invPKey, invPLbl,
                    "SETTLE", "Chốt tất toán = 0", zeroSettled, "Tất toán nhanh đưa dư nợ về 0 ₫", inv.Notes, "ZERO_SETTLE"));
                allPayments.Add(new SupplierPaymentEntryVm(
                    0, "CHỐT = 0", inv.IssuedAt, invDispDt, invPKey, invPLbl,
                    "SETTLE", "Chốt tất toán = 0", zeroSettled, "ZERO_SETTLE",
                    inv.Id, inv.No, invPLbl, kindLabel, "Chốt tất toán công nợ = 0 ₫", inv.Notes));
            }

            var itemSummary = invLines.Count > 0
                ? string.Join(" · ", invLines.Take(4).Select(l =>
                    $"{(string.IsNullOrWhiteSpace(l.ProductSku) ? "" : $"[{l.ProductSku}] ")}{l.Description} (SL: {l.Quantity:N0} × {l.UnitPrice:N0} ₫)"))
                  + (invLines.Count > 4 ? $" (+{invLines.Count - 4} dòng khác)" : "")
                : inv.Notes;

            allPayables.Add(new SupplierPayableDocVm(
                InvoiceId: inv.Id,
                InvoiceNo: inv.No,
                PayableKindCode: kindCode,
                PayableKindLabel: kindLabel,
                IssuedAt: inv.IssuedAt,
                IssuedAtDisplay: invDispDt,
                PeriodKey: invPKey,
                PeriodLabel: invPLbl,
                DueAtDisplay: VnDateTimeHelper.FormatDateOnly(inv.DueAt),
                RefOrderCode: inv.OrderCode,
                TotalVnd: inv.Total,
                PaidVnd: effectivePaid,
                BalanceVnd: balance,
                Status: inv.Status,
                IsLocked: inv.IsLocked,
                ItemSummary: itemSummary,
                Notes: inv.Notes,
                Lines: invLines,
                Settlements: settlements));
        }

        // 5. Bổ sung các Phiếu Chi trực tiếp cho Nhà cung cấp (không gắn phân bổ công nợ hóa đơn, nếu có)
        var directOutPays = Query(c, @"
            SELECT p.id,
                   p.payment_no,
                   CASE
                     WHEN length(trim(COALESCE(p.paid_at,''))) > 10 THEN replace(substr(trim(p.paid_at),1,19),'T',' ')
                     WHEN p.created_at IS NOT NULL AND substr(datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(p.paid_at)
                       THEN datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours')
                     ELSE trim(COALESCE(NULLIF(p.paid_at,''), substr(COALESCE(p.created_at,''),1,10))) || ' 00:00:00'
                   END AS resolved_paid_at,
                   p.method,
                   p.amount_vnd,
                   COALESCE(ec.name, 'Chi trực tiếp Nhà cung cấp'),
                   COALESCE(p.reference_doc, ''),
                   COALESCE(p.notes, '')
            FROM payments p
            LEFT JOIN expense_categories ec ON ec.id = p.expense_category_id
            WHERE p.deleted_at IS NULL
              AND p.direction = 'OUT'
              AND p.supplier_id = $sid
              AND NOT EXISTS (SELECT 1 FROM payment_allocations pa WHERE pa.payment_id = p.id AND pa.deleted_at IS NULL)
            ORDER BY resolved_paid_at DESC, p.id DESC",
            r => (
                PayId: L(r, 0),
                PayNo: S(r, 1),
                PaidAt: S(r, 2),
                Method: S(r, 3),
                Amt: Math.Max(0, L(r, 4)),
                CatName: S(r, 5),
                RefDoc: S(r, 6),
                Notes: S(r, 7)
            ),
            ("$sid", sup.Id));

        long totalDirectOut = 0;
        foreach (var dp in directOutPays)
        {
            totalDirectOut += dp.Amt;
            var (pKey, pLbl, pDisp) = ResolvePeriodAndDisplay(dp.PaidAt);
            allPayments.Add(new SupplierPaymentEntryVm(
                PaymentId: dp.PayId,
                PaymentNo: dp.PayNo,
                PaidAt: dp.PaidAt,
                PaidAtDisplay: pDisp,
                PeriodKey: pKey,
                PeriodLabel: pLbl,
                Method: dp.Method,
                MethodLabel: dp.Method == "CASH" ? "Tiền mặt" : "Ngân hàng",
                AmountVnd: dp.Amt,
                PaymentSourceKind: "DIRECT_OUT",
                ForInvoiceId: null,
                ForInvoiceNo: string.IsNullOrWhiteSpace(dp.RefDoc) ? "Chi trực tiếp (Ngoài công nợ)" : dp.RefDoc,
                ForInvoicePeriodLabel: pLbl,
                ForPayableKindLabel: "Chi trực tiếp ngoài công nợ",
                CategoryName: dp.CatName,
                Notes: dp.Notes));
        }

        allPayments = allPayments
            .OrderByDescending(x => x.PeriodKey)
            .ThenByDescending(x => x.PaidAt)
            .ThenByDescending(x => x.PaymentId)
            .ToList();

        // 6. Tổng hợp dòng chảy theo từng Tháng (Cũ -> Mới để tính Dư nợ đầu tháng & Dư nợ lũy kế cuối tháng chuẩn xác, sau đó đảo Mới -> Cũ để hiển thị)
        var allMonthKeys = allPayables.Select(x => x.PeriodKey)
            .Concat(allPayments.Select(x => x.PeriodKey))
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var monthlyChrono = new List<SupplierMonthlyLedgerVm>(allMonthKeys.Count);
        long runningDebt = 0;
        foreach (var mKey in allMonthKeys)
        {
            var mPayables = allPayables
                .Where(x => string.Equals(x.PeriodKey, mKey, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.IssuedAt)
                .ThenByDescending(x => x.InvoiceId)
                .ToList();
            var mPayments = allPayments
                .Where(x => string.Equals(x.PeriodKey, mKey, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var mLabel = mPayables.FirstOrDefault()?.PeriodLabel
                      ?? mPayments.FirstOrDefault()?.PeriodLabel
                      ?? (mKey.Length >= 7 ? $"Tháng {mKey.Substring(5, 2)}/{mKey[..4]}" : mKey);

            var opening = runningDebt;
            var incService = mPayables.Where(x => x.PayableKindCode is "RENEWAL_NCC" or "PARTNER_INSTALL").Sum(x => x.TotalVnd);
            var incTotal = mPayables.Sum(x => x.TotalVnd);
            var incPurchase = Math.Max(0, incTotal - incService);
            var paidDebtInMonth = mPayments.Where(x => x.PaymentSourceKind != "DIRECT_OUT").Sum(x => x.AmountVnd);
            var directExpInMonth = mPayments.Where(x => x.PaymentSourceKind == "DIRECT_OUT").Sum(x => x.AmountVnd);
            var closing = opening + incTotal - paidDebtInMonth;
            var unpaidThisMonthDocs = mPayables.Sum(x => x.BalanceVnd);

            monthlyChrono.Add(new SupplierMonthlyLedgerVm(
                PeriodKey: mKey,
                PeriodLabel: mLabel,
                OpeningDebtVnd: opening,
                IncurredPurchaseVnd: incPurchase,
                IncurredServiceCostVnd: incService,
                IncurredTotalVnd: incTotal,
                PaidForDebtInMonthVnd: paidDebtInMonth,
                DirectExpenseInMonthVnd: directExpInMonth,
                ClosingCumulativeDebtVnd: closing,
                UnpaidOfThisMonthDocsVnd: unpaidThisMonthDocs,
                PayablesInMonth: mPayables,
                PaymentsInMonth: mPayments));

            runningDebt = closing;
        }

        monthlyChrono.Reverse();

        var totPayable = allPayables.Sum(x => x.TotalVnd);
        var totRenPartner = allPayables.Where(x => x.PayableKindCode is "RENEWAL_NCC" or "PARTNER_INSTALL").Sum(x => x.TotalVnd);
        var totPurch = Math.Max(0, totPayable - totRenPartner);
        var totPaidDebt = allPayables.Sum(x => x.PaidVnd);
        var totRemain = allPayables.Sum(x => x.BalanceVnd);

        return new SupplierLedgerDetailVm(
            SupplierId: sup.Id,
            SupplierCode: sup.Code,
            SupplierName: sup.Name,
            GroupName: sup.GroupName,
            Phone: sup.Phone,
            TaxCode: sup.TaxCode,
            Address: sup.Address,
            BankName: sup.BankName,
            BankAccountHolder: sup.BankHolder,
            BankAccountNumber: sup.BankNumber,
            TotalPayableVnd: totPayable,
            TotalPurchaseVnd: totPurch,
            TotalRenewalAndPartnerVnd: totRenPartner,
            TotalPaidDebtVnd: totPaidDebt,
            TotalDirectOutVnd: totalDirectOut,
            TotalRemainingDebtVnd: totRemain,
            PaidCashVnd: paidCash,
            PaidBankVnd: paidBank,
            PaidOffsetOrSettleVnd: paidOffsetOrSettle,
            Months: monthlyChrono,
            AllPayables: allPayables,
            AllPayments: allPayments);
    }

    public CustomerLedgerDetailVm? GetCustomerReportLedger(long customerId)
    {
        if (customerId <= 0) return null;
        using var c = Open();

        var cust = Query(c, @"
            SELECT cu.id,
                   COALESCE(cu.code, ''),
                   COALESCE(cu.name, ''),
                   COALESCE(cu.representative_name, ''),
                   CASE
                     WHEN sg.id IS NOT NULL THEN COALESCE(cg.name, '') || ' › ' || sg.name
                     WHEN pg.id IS NOT NULL THEN pg.name || ' › ' || COALESCE(cg.name, '')
                     ELSE COALESCE(NULLIF(cg.name, ''), 'Khách lẻ / Chưa phân nhóm')
                   END AS full_group_name,
                   COALESCE(cu.phone, ''),
                   COALESCE(cu.address, ''),
                   COALESCE(sl.code || ' — ' || sl.full_name, NULLIF(cu.source_name, ''), '—'),
                   (SELECT COUNT(*) FROM activations a WHERE a.customer_id = cu.id AND a.deleted_at IS NULL AND COALESCE(a.is_pre_declared, 0) = 0)
            FROM customers cu
            LEFT JOIN customer_groups cg ON cg.id = cu.group_id
            LEFT JOIN customer_groups pg ON pg.id = cg.parent_id
            LEFT JOIN customer_groups sg ON sg.id = cu.sub_group_id AND sg.deleted_at IS NULL
            LEFT JOIN v7_sellers sl ON sl.id = cu.seller_id
            WHERE cu.id = $cid AND cu.deleted_at IS NULL",
            r => (
                Id: L(r, 0),
                Code: S(r, 1),
                Name: S(r, 2),
                RepName: S(r, 3),
                FullGroup: S(r, 4),
                Phone: S(r, 5),
                Address: S(r, 6),
                SellerDisplay: S(r, 7),
                DeviceCount: L(r, 8)
            ),
            ("$cid", customerId)).FirstOrDefault();

        if (cust.Id == 0) return null;

        static (string PeriodKey, string PeriodLabel, string DisplayDt) ResolvePeriodAndDisplay(string? rawDt)
        {
            var dt = VnDateTimeHelper.ParseDbTimestamp(rawDt, false);
            if (dt.HasValue)
            {
                return (
                    $"{dt.Value.Year:0000}-{dt.Value.Month:00}",
                    $"Tháng {dt.Value.Month:00}/{dt.Value.Year}",
                    VnDateTimeHelper.FormatDisplay(rawDt, false)
                );
            }
            var s = (rawDt ?? "").Trim();
            if (s.Length >= 7 && s[4] == '-'
                && int.TryParse(s[..4], out var y)
                && int.TryParse(s.Substring(5, 2), out var m)
                && y is >= 2000 and <= 2100
                && m is >= 1 and <= 12)
            {
                return ($"{y:0000}-{m:00}", $"Tháng {m:00}/{y}", VnDateTimeHelper.FormatDisplay(s, false));
            }
            var today = VnDateTimeHelper.TodayVn;
            return ($"{today.Year:0000}-{today.Month:00}", $"Tháng {today.Month:00}/{today.Year}", string.IsNullOrWhiteSpace(s) ? "—" : s);
        }

        static (string KindCode, string KindLabel) ClassifyCustomerReceivableKind(string invoiceNo, string invoiceType, string orderKind)
        {
            var no = (invoiceNo ?? "").Trim().ToUpperInvariant();
            var t = (invoiceType ?? "").Trim().ToUpperInvariant();
            var ok = (orderKind ?? "").Trim().ToUpperInvariant();

            if (no.StartsWith("HD-KH", StringComparison.Ordinal) && no.Contains("-T", StringComparison.Ordinal))
                return ("OPENING", "Công nợ đầu kỳ / Chốt kỳ trước");
            if (t == "RENEWAL" || no.StartsWith("GH-", StringComparison.Ordinal) || ok == "RENEWAL")
                return ("RENEWAL", "Gia hạn dịch vụ thiết bị (GH7)");
            if (ok == "COMMERCIAL")
                return ("COMMERCIAL", "Bán hàng thương mại (TM7)");
            return ("INSTALL", "Lắp đặt thiết bị & dịch vụ (SO7)");
        }

        // 1. Nạp toàn bộ chứng từ Phát sinh Phải thu của Khách hàng (SALE / RENEWAL)
        var rawInvs = Query(c, @"
            SELECT i.id,
                   i.invoice_no,
                   i.invoice_type,
                   CASE
                     WHEN length(trim(COALESCE(i.issued_at,''))) > 10 THEN replace(substr(trim(i.issued_at),1,19),'T',' ')
                     WHEN i.created_at IS NOT NULL AND substr(datetime(replace(substr(i.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(i.issued_at)
                       THEN datetime(replace(substr(i.created_at,1,19),'T',' '),'+7 hours')
                     ELSE trim(COALESCE(NULLIF(i.issued_at,''), substr(COALESCE(i.created_at,''),1,10))) || ' 00:00:00'
                   END AS resolved_issued_at,
                   COALESCE(i.due_at, ''),
                   COALESCE(o.id, 0),
                   COALESCE(o.code, ''),
                   COALESCE(NULLIF(o.order_kind, ''), CASE WHEN COALESCE(o.no_install_fee, 0) = 1 THEN 'COMMERCIAL' ELSE '' END),
                   i.amount_vnd,
                   COALESCE(i.offset_vnd, 0),
                   COALESCE((SELECT SUM(pa.allocated_vnd) FROM payment_allocations pa WHERE pa.invoice_id = i.id AND pa.deleted_at IS NULL), 0) AS alloc_paid,
                   i.status,
                   COALESCE(i.is_locked, 0),
                   COALESCE(i.notes, '')
            FROM invoices i
            LEFT JOIN renewals rn ON rn.id = i.renewal_id AND rn.deleted_at IS NULL
            LEFT JOIN v7_orders o ON o.id = COALESCE(i.v7_order_id, rn.v7_order_id) AND o.deleted_at IS NULL
            WHERE i.deleted_at IS NULL
              AND i.status <> 'VOID'
              AND i.invoice_type IN ('SALE', 'RENEWAL')
              AND i.customer_id = $cid
            ORDER BY resolved_issued_at DESC, i.id DESC",
            r => (
                Id: L(r, 0),
                No: S(r, 1),
                InvType: S(r, 2),
                IssuedAt: S(r, 3),
                DueAt: S(r, 4),
                OrderId: L(r, 5),
                OrderCode: S(r, 6),
                OrderKind: S(r, 7),
                Total: Math.Max(0, L(r, 8)),
                Offset: Math.Max(0, L(r, 9)),
                AllocPaid: Math.Max(0, L(r, 10)),
                Status: S(r, 11),
                IsLocked: L(r, 12) == 1,
                Notes: S(r, 13)
            ),
            ("$cid", cust.Id));

        var invIds = rawInvs.Select(x => x.Id).ToHashSet();

        // 2. Nạp dòng chi tiết (invoice_lines) của các chứng từ Khách hàng này
        var linesByInv = new Dictionary<long, List<InvoiceLineVm>>();
        if (invIds.Count > 0)
        {
            var idCsv = string.Join(",", invIds);
            var rawLines = Query(c, $@"
                SELECT il.id, il.invoice_id, COALESCE(il.description,''), COALESCE(p.sku,''), il.quantity, il.unit_price_vnd
                FROM invoice_lines il
                LEFT JOIN products p ON p.id = il.product_id
                WHERE il.deleted_at IS NULL AND il.invoice_id IN ({idCsv})
                ORDER BY il.invoice_id, il.id",
                r => new InvoiceLineVm(L(r, 0), L(r, 1), S(r, 2), S(r, 3), L(r, 4), L(r, 5)));
            foreach (var ln in rawLines)
            {
                if (!linesByInv.TryGetValue(ln.InvoiceId, out var list))
                {
                    list = [];
                    linesByInv[ln.InvoiceId] = list;
                }
                list.Add(ln);
            }
        }

        // 3. Nạp toàn bộ khoản Đã thu phân bổ (payment_allocations) gắn với các chứng từ Khách hàng này
        var allocsByInv = new Dictionary<long, List<CustomerReceivableSettlementVm>>();
        if (invIds.Count > 0)
        {
            var idCsv = string.Join(",", invIds);
            var rawAllocs = Query(c, $@"
                SELECT pa.invoice_id,
                       p.id,
                       p.payment_no,
                       CASE
                         WHEN length(trim(COALESCE(p.paid_at,''))) > 10 THEN replace(substr(trim(p.paid_at),1,19),'T',' ')
                         WHEN p.created_at IS NOT NULL AND substr(datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(p.paid_at)
                           THEN datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours')
                         ELSE trim(COALESCE(NULLIF(p.paid_at,''), substr(COALESCE(p.created_at,''),1,10))) || ' 00:00:00'
                       END AS resolved_paid_at,
                       p.method,
                       pa.allocated_vnd,
                       COALESCE(ec.name, 'Thu tiền công nợ Khách hàng / Đại lý'),
                       COALESCE(p.notes, '')
                FROM payment_allocations pa
                JOIN payments p ON p.id = pa.payment_id AND p.deleted_at IS NULL
                LEFT JOIN expense_categories ec ON ec.id = p.expense_category_id
                WHERE pa.deleted_at IS NULL AND pa.invoice_id IN ({idCsv})
                ORDER BY resolved_paid_at ASC, pa.id ASC",
                r => (
                    InvId: L(r, 0),
                    PayId: L(r, 1),
                    PayNo: S(r, 2),
                    PaidAt: S(r, 3),
                    Method: S(r, 4),
                    Amt: Math.Max(0, L(r, 5)),
                    CatName: S(r, 6),
                    Notes: S(r, 7)
                ));

            foreach (var al in rawAllocs)
            {
                if (!allocsByInv.TryGetValue(al.InvId, out var list))
                {
                    list = [];
                    allocsByInv[al.InvId] = list;
                }
                var (pKey, pLbl, pDisp) = ResolvePeriodAndDisplay(al.PaidAt);
                list.Add(new CustomerReceivableSettlementVm(
                    PaymentId: al.PayId,
                    PaymentNo: al.PayNo,
                    PaidAt: al.PaidAt,
                    PaidAtDisplay: pDisp,
                    PaidPeriodKey: pKey,
                    PaidPeriodLabel: pLbl,
                    Method: al.Method,
                    MethodLabel: al.Method == "CASH" ? "Tiền mặt" : "Ngân hàng",
                    AmountVnd: al.Amt,
                    CategoryName: al.CatName,
                    Notes: al.Notes,
                    ItemKind: "ALLOCATION"));
            }
        }

        // 4. Dựng danh sách Chứng từ Phát sinh Phải thu & Bút toán Đã thu / Đã chi
        var allReceivables = new List<CustomerReceivableDocVm>(rawInvs.Count);
        var allPayments = new List<CustomerPaymentEntryVm>();
        var invoicesByOrderId = new Dictionary<long, List<CustomerReceivableDocVm>>();

        long collectedCash = 0, collectedBank = 0, collectedOffsetOrSettle = 0;

        foreach (var inv in rawInvs)
        {
            var (invPKey, invPLbl, invDispDt) = ResolvePeriodAndDisplay(inv.IssuedAt);
            var (kindCode, kindLabel) = ClassifyCustomerReceivableKind(inv.No, inv.InvType, inv.OrderKind);
            var invLines = linesByInv.TryGetValue(inv.Id, out var lns) ? lns : [];
            var settlements = allocsByInv.TryGetValue(inv.Id, out var als) ? new List<CustomerReceivableSettlementVm>(als) : [];

            var effectivePaid = string.Equals(inv.Status, "PAID", StringComparison.OrdinalIgnoreCase)
                ? inv.Total
                : Math.Min(inv.Total, inv.AllocPaid + inv.Offset);
            var balance = Math.Max(0, inv.Total - effectivePaid);

            foreach (var al in settlements)
            {
                if (al.Method == "CASH") collectedCash += al.AmountVnd;
                else collectedBank += al.AmountVnd;

                allPayments.Add(new CustomerPaymentEntryVm(
                    PaymentId: al.PaymentId,
                    PaymentNo: al.PaymentNo,
                    Direction: "IN",
                    PaidAt: al.PaidAt,
                    PaidAtDisplay: al.PaidAtDisplay,
                    PeriodKey: al.PaidPeriodKey,
                    PeriodLabel: al.PaidPeriodLabel,
                    Method: al.Method,
                    MethodLabel: al.MethodLabel,
                    AmountVnd: al.AmountVnd,
                    EntrySourceKind: "ALLOCATION",
                    ForInvoiceId: inv.Id,
                    ForInvoiceNo: inv.No,
                    ForInvoicePeriodLabel: invPLbl,
                    ForReceivableKindLabel: kindLabel,
                    RefOrderCode: inv.OrderCode,
                    CategoryName: al.CategoryName,
                    Notes: al.Notes));
            }

            if (inv.Offset > 0)
            {
                collectedOffsetOrSettle += inv.Offset;
                var isReturnOffset = inv.Notes.Contains("TH7-", StringComparison.OrdinalIgnoreCase)
                                  || inv.Notes.Contains("trả hàng", StringComparison.OrdinalIgnoreCase);
                var offCode = isReturnOffset ? "CẤN TRỪ TRẢ HÀNG" : "CẤN TRỪ";
                var offLabel = isReturnOffset ? "Cấn trừ trả hàng bán (TH7)" : "Cấn trừ công nợ trực tiếp";
                settlements.Add(new CustomerReceivableSettlementVm(
                    0, offCode, inv.IssuedAt, invDispDt, invPKey, invPLbl,
                    "OFFSET", offLabel, inv.Offset, offLabel, inv.Notes, "OFFSET"));
                allPayments.Add(new CustomerPaymentEntryVm(
                    0, offCode, "IN", inv.IssuedAt, invDispDt, invPKey, invPLbl,
                    "OFFSET", offLabel, inv.Offset, "OFFSET",
                    inv.Id, inv.No, invPLbl, kindLabel, inv.OrderCode, offLabel, inv.Notes));
            }

            var zeroSettled = string.Equals(inv.Status, "PAID", StringComparison.OrdinalIgnoreCase)
                ? Math.Max(0, inv.Total - inv.AllocPaid - inv.Offset)
                : 0L;
            if (zeroSettled > 0)
            {
                collectedOffsetOrSettle += zeroSettled;
                settlements.Add(new CustomerReceivableSettlementVm(
                    0, "CHỐT = 0", inv.IssuedAt, invDispDt, invPKey, invPLbl,
                    "SETTLE", "Chốt tất toán = 0", zeroSettled, "Tất toán nhanh đưa dư nợ về 0 ₫", inv.Notes, "ZERO_SETTLE"));
                allPayments.Add(new CustomerPaymentEntryVm(
                    0, "CHỐT = 0", "IN", inv.IssuedAt, invDispDt, invPKey, invPLbl,
                    "SETTLE", "Chốt tất toán = 0", zeroSettled, "ZERO_SETTLE",
                    inv.Id, inv.No, invPLbl, kindLabel, inv.OrderCode, "Chốt tất toán công nợ = 0 ₫", inv.Notes));
            }

            var itemSummary = invLines.Count > 0
                ? string.Join(" · ", invLines.Take(4).Select(l =>
                    $"{(string.IsNullOrWhiteSpace(l.ProductSku) ? "" : $"[{l.ProductSku}] ")}{l.Description} (SL: {l.Quantity:N0} × {l.UnitPrice:N0} ₫)"))
                  + (invLines.Count > 4 ? $" (+{invLines.Count - 4} dòng khác)" : "")
                : inv.Notes;

            var docVm = new CustomerReceivableDocVm(
                InvoiceId: inv.Id,
                InvoiceNo: inv.No,
                ReceivableKindCode: kindCode,
                ReceivableKindLabel: kindLabel,
                IssuedAt: inv.IssuedAt,
                IssuedAtDisplay: invDispDt,
                PeriodKey: invPKey,
                PeriodLabel: invPLbl,
                DueAtDisplay: VnDateTimeHelper.FormatDateOnly(inv.DueAt),
                RefOrderId: inv.OrderId > 0 ? inv.OrderId : null,
                RefOrderCode: inv.OrderCode,
                TotalVnd: inv.Total,
                PaidVnd: effectivePaid,
                BalanceVnd: balance,
                Status: inv.Status,
                IsLocked: inv.IsLocked,
                ItemSummary: itemSummary,
                Notes: inv.Notes,
                Lines: invLines,
                Settlements: settlements);

            allReceivables.Add(docVm);

            if (inv.OrderId > 0)
            {
                if (!invoicesByOrderId.TryGetValue(inv.OrderId, out var ordInvs))
                {
                    ordInvs = [];
                    invoicesByOrderId[inv.OrderId] = ordInvs;
                }
                ordInvs.Add(docVm);
            }
        }

        // 5. Bổ sung các Phiếu Thu trực tiếp (IN) & Phiếu Chi hoàn tiền / chiết khấu (OUT) của Khách hàng (không gắn payment_allocations)
        var directCustomerPays = Query(c, @"
            SELECT p.id,
                   p.payment_no,
                   COALESCE(p.direction, 'IN'),
                   CASE
                     WHEN length(trim(COALESCE(p.paid_at,''))) > 10 THEN replace(substr(trim(p.paid_at),1,19),'T',' ')
                     WHEN p.created_at IS NOT NULL AND substr(datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(p.paid_at)
                       THEN datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours')
                     ELSE trim(COALESCE(NULLIF(p.paid_at,''), substr(COALESCE(p.created_at,''),1,10))) || ' 00:00:00'
                   END AS resolved_paid_at,
                   p.method,
                   p.amount_vnd,
                   COALESCE(ec.name, CASE WHEN p.direction='OUT' THEN 'Chi hoàn tiền / Chiết khấu Khách hàng' ELSE 'Thu trực tiếp Khách hàng' END),
                   COALESCE(o.code, ''),
                   COALESCE(p.reference_doc, ''),
                   COALESCE(p.notes, '')
            FROM payments p
            LEFT JOIN expense_categories ec ON ec.id = p.expense_category_id
            LEFT JOIN v7_orders o ON o.id = p.v7_order_id AND o.deleted_at IS NULL
            WHERE p.deleted_at IS NULL
              AND p.customer_id = $cid
              AND NOT EXISTS (SELECT 1 FROM payment_allocations pa WHERE pa.payment_id = p.id AND pa.deleted_at IS NULL)
            ORDER BY resolved_paid_at DESC, p.id DESC",
            r => (
                PayId: L(r, 0),
                PayNo: S(r, 1),
                Dir: S(r, 2),
                PaidAt: S(r, 3),
                Method: S(r, 4),
                Amt: Math.Max(0, L(r, 5)),
                CatName: S(r, 6),
                OrderCode: S(r, 7),
                RefDoc: S(r, 8),
                Notes: S(r, 9)
            ),
            ("$cid", cust.Id));

        long totalDirectIn = 0, totalDirectOutRefund = 0;
        foreach (var dp in directCustomerPays)
        {
            var isOut = string.Equals(dp.Dir, "OUT", StringComparison.OrdinalIgnoreCase);
            if (isOut) totalDirectOutRefund += dp.Amt;
            else totalDirectIn += dp.Amt;

            var (pKey, pLbl, pDisp) = ResolvePeriodAndDisplay(dp.PaidAt);
            var refTarget = !string.IsNullOrWhiteSpace(dp.RefDoc)
                ? dp.RefDoc
                : (!string.IsNullOrWhiteSpace(dp.OrderCode)
                    ? dp.OrderCode
                    : (isOut ? "Phiếu chi hoàn / CK Khách hàng" : "Thu trực tiếp ngoài công nợ"));

            allPayments.Add(new CustomerPaymentEntryVm(
                PaymentId: dp.PayId,
                PaymentNo: dp.PayNo,
                Direction: isOut ? "OUT" : "IN",
                PaidAt: dp.PaidAt,
                PaidAtDisplay: pDisp,
                PeriodKey: pKey,
                PeriodLabel: pLbl,
                Method: dp.Method,
                MethodLabel: dp.Method == "CASH" ? "Tiền mặt" : "Ngân hàng",
                AmountVnd: dp.Amt,
                EntrySourceKind: isOut ? "DIRECT_OUT" : "DIRECT_IN",
                ForInvoiceId: null,
                ForInvoiceNo: refTarget,
                ForInvoicePeriodLabel: pLbl,
                ForReceivableKindLabel: isOut ? "Đã chi hoàn tiền / Chiết khấu KH" : "Thu trực tiếp ngoài công nợ",
                RefOrderCode: dp.OrderCode,
                CategoryName: dp.CatName,
                Notes: dp.Notes));
        }

        allPayments = allPayments
            .OrderByDescending(x => x.PeriodKey)
            .ThenByDescending(x => x.PaidAt)
            .ThenByDescending(x => x.PaymentId)
            .ToList();

        // 6. Nạp toàn bộ Đơn hàng tương ứng của Khách hàng (SO7 · TM7 · GH7 · KG7 — không giới hạn 350 dòng)
        var rawOrders = Query(c, @"
            SELECT o.id,
                   o.code,
                   COALESCE(NULLIF(o.order_kind,''), CASE WHEN COALESCE(o.no_install_fee,0)=1 THEN 'COMMERCIAL' ELSE 'INSTALL' END) AS ord_kind,
                   o.status,
                   COALESCE(o.source, 'INTERNAL'),
                   COALESCE(o.deduct_stock, 1),
                   CASE
                     WHEN length(trim(COALESCE(o.activated_at,''))) >= 10 AND substr(trim(COALESCE(o.activated_at,'')),5,1)='-'
                       THEN trim(o.activated_at) || CASE WHEN length(trim(o.activated_at))=10 THEN ' 00:00:00' ELSE '' END
                     WHEN o.completed_at IS NOT NULL AND trim(o.completed_at) <> ''
                       THEN datetime(replace(substr(trim(o.completed_at),1,19),'T',' '), '+7 hours')
                     ELSE datetime(replace(substr(trim(COALESCE(o.created_at,'')),1,19),'T',' '), '+7 hours')
                   END AS resolved_ord_dt,
                   COALESCE(sl.code || ' — ' || sl.full_name, NULLIF(o.sale_source,''), NULLIF(cu.source_name,''), u.display_name, '—') AS seller_disp,
                   COALESCE(NULLIF(o.installer,''), ''),
                   COALESCE(o.contact_name, ''),
                   COALESCE(o.plate_no, ''),
                   COALESCE(o.unit_price_vnd, 0),
                   COALESCE((SELECT op.code FROM v7_orders op WHERE op.id = o.parent_consignment_order_id LIMIT 1), ''),
                   COALESCE(o.notes, '')
            FROM v7_orders o
            JOIN customers cu ON cu.id = o.customer_id
            LEFT JOIN app_users u ON u.id = o.seller_id
            LEFT JOIN v7_sellers sl ON sl.id = COALESCE(o.seller_record_id, cu.seller_id)
            WHERE o.deleted_at IS NULL
              AND o.customer_id = $cid
            ORDER BY o.id DESC",
            r => (
                Id: L(r, 0),
                Code: S(r, 1),
                Kind: S(r, 2),
                Status: S(r, 3),
                Source: S(r, 4),
                DeductStock: L(r, 5) == 1,
                OrdDt: S(r, 6),
                SellerDisp: S(r, 7),
                InstallerDisp: S(r, 8),
                ContactName: S(r, 9),
                PlateNo: S(r, 10),
                HeaderPrice: L(r, 11),
                ParentKgCode: S(r, 12),
                Notes: S(r, 13)
            ),
            ("$cid", cust.Id));

        var ordIds = rawOrders.Select(x => x.Id).ToHashSet();
        var ordLinesByOrder = new Dictionary<long, List<CustomerOrderLineItemVm>>();
        var returnsByOrder = new Dictionary<long, List<(string Code, long Qty, long NetCreditVnd)>>();

        if (ordIds.Count > 0)
        {
            var ordIdCsv = string.Join(",", ordIds);
            var rawOrdLines = Query(c, $@"
                SELECT l.id,
                       l.order_id,
                       COALESCE(p.sku, ''),
                       COALESCE(p.name, ''),
                       COALESCE(p.is_serialized, 0),
                       l.quantity,
                       l.unit_price_vnd,
                       COALESCE(l.imei, ''),
                       COALESCE(l.plate_no, ''),
                       COALESCE(l.consignment_line_status, ''),
                       COALESCE((SELECT oc.code FROM v7_orders oc WHERE oc.id = l.consumed_by_order_id LIMIT 1), ''),
                       COALESCE(l.prev_expiry, ''),
                       COALESCE(l.new_expiry, '')
                FROM v7_order_lines l
                JOIN products p ON p.id = l.product_id
                WHERE l.deleted_at IS NULL AND l.order_id IN ({ordIdCsv})
                ORDER BY l.order_id DESC, l.id ASC",
                r => (
                    OrderId: L(r, 1),
                    Item: new CustomerOrderLineItemVm(
                        LineId: L(r, 0),
                        ProductSku: S(r, 2),
                        ProductName: S(r, 3),
                        IsSerialized: L(r, 4) == 1,
                        Quantity: Math.Max(0, L(r, 5)),
                        UnitPriceVnd: Math.Max(0, L(r, 6)),
                        LineTotalVnd: Math.Max(0, L(r, 5)) * Math.Max(0, L(r, 6)),
                        Imei: S(r, 7),
                        PlateNo: S(r, 8),
                        ConsignmentStatus: S(r, 9),
                        ConsumedByOrderCode: S(r, 10),
                        PrevExpiry: S(r, 11),
                        NewExpiry: S(r, 12))
                ));

            foreach (var ol in rawOrdLines)
            {
                if (!ordLinesByOrder.TryGetValue(ol.OrderId, out var list))
                {
                    list = [];
                    ordLinesByOrder[ol.OrderId] = list;
                }
                list.Add(ol.Item);
            }

            if (Query(c, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='v7_sales_returns'", r => L(r, 0)).FirstOrDefault() > 0)
            {
                var rawRets = Query(c, $@"
                    SELECT order_id, return_code, quantity, return_amount_vnd - COALESCE(return_fee_vnd, 0)
                    FROM v7_sales_returns
                    WHERE deleted_at IS NULL AND order_id IN ({ordIdCsv})
                    ORDER BY id ASC",
                    r => (OrderId: L(r, 0), Code: S(r, 1), Qty: L(r, 2), NetVnd: L(r, 3)));
                foreach (var sr in rawRets)
                {
                    if (!returnsByOrder.TryGetValue(sr.OrderId, out var list))
                    {
                        list = [];
                        returnsByOrder[sr.OrderId] = list;
                    }
                    list.Add((sr.Code, sr.Qty, sr.NetVnd));
                }
            }
        }

        var allOrders = new List<CustomerOrderItemVm>(rawOrders.Count);
        foreach (var ord in rawOrders)
        {
            var oLines = ordLinesByOrder.TryGetValue(ord.Id, out var lns) ? lns : [];
            var linkedInvs = invoicesByOrderId.TryGetValue(ord.Id, out var li) ? li : [];

            // Nếu đơn hoàn thành có hóa đơn gắn kèm, ưu tiên lấy kỳ tháng theo chứng từ công nợ để khớp 100% kỳ tháng đối soát tài chính
            string ordPKey, ordPLbl, ordDispDt;
            if (linkedInvs.Count > 0)
            {
                var firstInv = linkedInvs[0];
                ordPKey = firstInv.PeriodKey;
                ordPLbl = firstInv.PeriodLabel;
                var (_, _, dDisp) = ResolvePeriodAndDisplay(ord.OrdDt);
                ordDispDt = dDisp;
            }
            else
            {
                (ordPKey, ordPLbl, ordDispDt) = ResolvePeriodAndDisplay(ord.OrdDt);
            }

            var kindLabel = ord.Kind switch
            {
                "CONSIGNMENT" => "Đơn ký gửi (KG7)",
                "RENEWAL" => "Đơn gia hạn (GH7)",
                "COMMERCIAL" => "Đơn thương mại (TM7)",
                _ => "Đơn lắp đặt (SO7)"
            };

            var heldQty = ord.Kind == "CONSIGNMENT"
                ? oLines.Where(x => string.IsNullOrWhiteSpace(x.ConsignmentStatus) || x.ConsignmentStatus == "HELD").Sum(x => x.Quantity)
                : 0L;
            var instQty = ord.Kind == "CONSIGNMENT"
                ? oLines.Where(x => x.ConsignmentStatus == "INSTALLED").Sum(x => x.Quantity)
                : 0L;
            var retKgQty = ord.Kind == "CONSIGNMENT"
                ? oLines.Where(x => x.ConsignmentStatus == "RETURNED").Sum(x => x.Quantity)
                : 0L;

            var hasMissingImei = ord.Kind is not ("RENEWAL" or "CONSIGNMENT")
                              && ord.Status == "COMPLETED"
                              && oLines.Any(x => x.IsSerialized && (string.IsNullOrWhiteSpace(x.Imei) || x.Imei.StartsWith("KHO-", StringComparison.OrdinalIgnoreCase) || x.Imei.StartsWith("CHO-", StringComparison.OrdinalIgnoreCase)));

            var statusLabel = ord.Kind == "CONSIGNMENT"
                ? (ord.Status == "CANCELLED"
                    ? "Đã hủy ký gửi"
                    : heldQty > 0 ? $"Đang ký gửi (Giữ {heldQty:N0}/{oLines.Sum(x => x.Quantity):N0})" : "Đã tất toán ký gửi")
                : ord.Status switch
                {
                    "COMPLETED" => hasMissingImei ? "Đã HT (Chờ nhập IMEI)" : "Đã hoàn thành",
                    "CANCELLED" => "Đã hủy",
                    "ASSIGNED" => "Đã điều phối KT",
                    "APPROVED" => "Đã duyệt chờ lắp",
                    _ => "Chờ duyệt / Đang xử lý"
                };

            var totalQty = oLines.Count > 0 ? oLines.Sum(x => x.Quantity) : 1L;
            var orderAmt = ord.Kind == "CONSIGNMENT"
                ? 0L
                : (oLines.Count > 0 ? oLines.Sum(x => x.LineTotalVnd) : Math.Max(0, ord.HeaderPrice));

            var linkedInvNos = linkedInvs.Count == 0
                ? ""
                : (linkedInvs.Count <= 2
                    ? string.Join(", ", linkedInvs.Select(x => x.InvoiceNo))
                    : $"{linkedInvs[0].InvoiceNo}, {linkedInvs[1].InvoiceNo} (+{linkedInvs.Count - 2} CT)");

            var srSummary = returnsByOrder.TryGetValue(ord.Id, out var srs) && srs.Count > 0
                ? string.Join(" · ", srs.Select(s => $"{s.Code} (-{s.NetCreditVnd:N0} ₫)"))
                : "";

            var contactPlate = !string.IsNullOrWhiteSpace(ord.ContactName) && !string.IsNullOrWhiteSpace(ord.PlateNo)
                ? $"{ord.ContactName} · BS: {ord.PlateNo}"
                : (!string.IsNullOrWhiteSpace(ord.ContactName) ? ord.ContactName : ord.PlateNo);

            allOrders.Add(new CustomerOrderItemVm(
                OrderId: ord.Id,
                OrderCode: ord.Code,
                OrderKind: ord.Kind,
                OrderKindLabel: kindLabel,
                Status: ord.Status,
                StatusLabel: statusLabel,
                Source: ord.Source,
                DeductStock: ord.DeductStock,
                OccurredAt: ord.OrdDt,
                OccurredAtDisplay: ordDispDt,
                PeriodKey: ordPKey,
                PeriodLabel: ordPLbl,
                SellerDisplay: ord.SellerDisp,
                InstallerDisplay: string.IsNullOrWhiteSpace(ord.InstallerDisp)
                    ? (ord.Kind == "RENEWAL" ? "Gia hạn dịch vụ" : ord.Kind == "COMMERCIAL" ? "Bán thương mại" : "—")
                    : ord.InstallerDisp,
                ContactOrPlateSummary: contactPlate,
                TotalQty: totalQty,
                OrderAmountVnd: orderAmt,
                ParentConsignmentCode: ord.ParentKgCode,
                ConsignmentHeldQty: heldQty,
                ConsignmentInstalledQty: instQty,
                ConsignmentReturnedQty: retKgQty,
                LinkedInvoiceCount: linkedInvs.Count,
                LinkedInvoiceNos: linkedInvNos,
                InvoicedTotalVnd: linkedInvs.Sum(x => x.TotalVnd),
                InvoicedPaidVnd: linkedInvs.Sum(x => x.PaidVnd),
                InvoicedBalanceVnd: linkedInvs.Sum(x => x.BalanceVnd),
                SalesReturnSummary: srSummary,
                Notes: ord.Notes,
                Lines: oLines));
        }

        // 7. Tổng hợp dòng chảy theo từng Tháng (Cũ -> Mới để tính Dư nợ đầu tháng & Dư nợ lũy kế cuối tháng, sau đó đảo Mới -> Cũ để hiển thị)
        var allMonthKeys = allReceivables.Select(x => x.PeriodKey)
            .Concat(allPayments.Select(x => x.PeriodKey))
            .Concat(allOrders.Select(x => x.PeriodKey))
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var monthlyChrono = new List<CustomerMonthlyLedgerVm>(allMonthKeys.Count);
        long runningDebt = 0;
        foreach (var mKey in allMonthKeys)
        {
            var mReceivables = allReceivables
                .Where(x => string.Equals(x.PeriodKey, mKey, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.IssuedAt)
                .ThenByDescending(x => x.InvoiceId)
                .ToList();
            var mPayments = allPayments
                .Where(x => string.Equals(x.PeriodKey, mKey, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var mOrders = allOrders
                .Where(x => string.Equals(x.PeriodKey, mKey, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.OrderId)
                .ToList();

            var mLabel = mReceivables.FirstOrDefault()?.PeriodLabel
                      ?? mPayments.FirstOrDefault()?.PeriodLabel
                      ?? mOrders.FirstOrDefault()?.PeriodLabel
                      ?? (mKey.Length >= 7 ? $"Tháng {mKey.Substring(5, 2)}/{mKey[..4]}" : mKey);

            var opening = runningDebt;
            var incRenewal = mReceivables.Where(x => x.ReceivableKindCode == "RENEWAL").Sum(x => x.TotalVnd);
            var incTotal = mReceivables.Sum(x => x.TotalVnd);
            var incSale = Math.Max(0, incTotal - incRenewal);

            var collectedDebtInMonth = mPayments
                .Where(x => x.Direction == "IN" && x.EntrySourceKind is not ("DIRECT_IN" or "DIRECT_OUT"))
                .Sum(x => x.AmountVnd);
            var directInMonth = mPayments
                .Where(x => x.EntrySourceKind == "DIRECT_IN")
                .Sum(x => x.AmountVnd);
            var directOutRefundMonth = mPayments
                .Where(x => x.EntrySourceKind == "DIRECT_OUT")
                .Sum(x => x.AmountVnd);

            var closing = opening + incTotal - collectedDebtInMonth;
            var unpaidThisMonthDocs = mReceivables.Sum(x => x.BalanceVnd);

            monthlyChrono.Add(new CustomerMonthlyLedgerVm(
                PeriodKey: mKey,
                PeriodLabel: mLabel,
                OpeningDebtVnd: opening,
                IncurredSaleVnd: incSale,
                IncurredRenewalVnd: incRenewal,
                IncurredTotalVnd: incTotal,
                CollectedForDebtInMonthVnd: collectedDebtInMonth,
                DirectInInMonthVnd: directInMonth,
                DirectOutRefundInMonthVnd: directOutRefundMonth,
                ClosingCumulativeDebtVnd: closing,
                UnpaidOfThisMonthDocsVnd: unpaidThisMonthDocs,
                ReceivablesInMonth: mReceivables,
                PaymentsInMonth: mPayments,
                OrdersInMonth: mOrders));

            runningDebt = closing;
        }

        monthlyChrono.Reverse();

        var totIncurred = allReceivables.Sum(x => x.TotalVnd);
        var totRenewal = allReceivables.Where(x => x.ReceivableKindCode == "RENEWAL").Sum(x => x.TotalVnd);
        var totSaleOpening = Math.Max(0, totIncurred - totRenewal);
        var totCollectedDebt = allReceivables.Sum(x => x.PaidVnd);
        var totRemain = allReceivables.Sum(x => x.BalanceVnd);

        var completedOrdCnt = allOrders.Count(x => x.OrderKind != "CONSIGNMENT" && string.Equals(x.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase));
        var processingOrdCnt = allOrders.Count(x => x.OrderKind != "CONSIGNMENT" && x.Status is not ("COMPLETED" or "CANCELLED"));
        var consignOrdCnt = allOrders.Count(x => x.OrderKind == "CONSIGNMENT" && x.Status != "CANCELLED");

        return new CustomerLedgerDetailVm(
            CustomerId: cust.Id,
            CustomerCode: cust.Code,
            CustomerName: cust.Name,
            RepresentativeName: cust.RepName,
            FullGroupName: cust.FullGroup,
            Phone: cust.Phone,
            Address: cust.Address,
            SellerDisplay: cust.SellerDisplay,
            ActiveDeviceCount: cust.DeviceCount,
            TotalIncurredVnd: totIncurred,
            TotalSaleAndOpeningVnd: totSaleOpening,
            TotalRenewalVnd: totRenewal,
            TotalCollectedDebtVnd: totCollectedDebt,
            TotalDirectInVnd: totalDirectIn,
            TotalDirectOutRefundVnd: totalDirectOutRefund,
            TotalRemainingDebtVnd: totRemain,
            CollectedCashVnd: collectedCash,
            CollectedBankVnd: collectedBank,
            CollectedOffsetOrSettleVnd: collectedOffsetOrSettle,
            TotalOrderCount: allOrders.Count,
            CompletedOrderCount: completedOrdCnt,
            ProcessingOrderCount: processingOrdCnt,
            ConsignmentOrderCount: consignOrdCnt,
            Months: monthlyChrono,
            AllReceivables: allReceivables,
            AllPayments: allPayments,
            AllOrders: allOrders);
    }
}
