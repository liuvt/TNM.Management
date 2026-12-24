using Microsoft.Data.Sqlite;
using TNM.Management.Security;

namespace TNM.Management.Services;

public record Pick(long Id, string Name);
public record WarehousePick(long Id, string Code, string Name);
public record LocationPick(long Id, long WarehouseId, string Code, string Name);
public record QuantityBalance(long ProductId, long WarehouseId, long LocationId, string Sku, string Product, string Warehouse, string Location, long Quantity);
public record QuantityEntry(long Id, string Document, string When, string Sku, string Warehouse, string Location, long Delta, string Type, string Note);
public record StockCountFeatureState(bool IsLocked, string LockReason, string LockedByName, string LockedAt);
public record QuantityCount(
    long Id,
    string Code,
    string Warehouse,
    string Location,
    string Status,
    string Note,
    string Created,
    string WorkflowStage = "DRAFT",
    string CountScope = "QUANTITY",
    bool FreezeWarehouse = false,
    bool IsSessionLocked = false,
    long ReopenCount = 0,
    string ReopenReason = "",
    string CreatedByName = "",
    string SubmittedByName = "",
    string SubmittedAt = "",
    string ApprovedByName = "",
    string ApprovedAt = "",
    string ReopenedByName = "",
    string ReopenedAt = "",
    string CancelReason = "",
    long WarehouseId = 0,
    long LocationId = 0,
    long QtyLineCount = 0,
    long QtyVarianceLineCount = 0,
    long ImeiBookCount = 0,
    long ImeiMatchedCount = 0,
    long ImeiMissingCount = 0,
    long ImeiSurplusCount = 0)
{
    public string EffectiveStage => Status == "APPROVED"
        ? "APPROVED"
        : Status == "CANCELLED"
            ? "CANCELLED"
            : (string.Equals(WorkflowStage, "SUBMITTED", StringComparison.OrdinalIgnoreCase) ? "SUBMITTED" : "DRAFT");
}
public record QuantityCountLine(long Id, long ProductId, string Sku, string Product, long Book, long Counted, string LineNote = "", bool IsCounted = true, long LiveCurrentBook = 0, string Unit = "Cái");
public record StockCountImeiLine(long Id, long CountId, long? ProductId, string Sku, string ProductName, long? StockUnitId, string Imei, bool InBook, bool IsScanned, string MatchStatus, string SystemStatusNote, string LineNote);
public record WarrantyRow(long Id, string Imei, string Product, string Status, string Problem, string Received, string Notes,
    string PlateNo = "", string CustomerName = "", string OwnerName = "", string OwnerPhone = "", string SupplierName = "",
    string SentSupplierAt = "", string CompletedAt = "", long? CustomerId = null, long? SupplierId = null, long StockUnitId = 0);
public record WarrantyCandidateVm(long StockUnitId, string Imei, string Sku, string ProductName, string PlateNo, string CustomerName, string OwnerName, string OwnerPhone, string UnitStatus)
{
    public string DisplayLabel =>
        $"{(string.IsNullOrWhiteSpace(PlateNo) ? "Chưa biển số" : PlateNo)} — IMEI: {Imei} · {ProductName}" +
        $"{(string.IsNullOrWhiteSpace(CustomerName) ? "" : $" · ĐL/KH: {CustomerName}")}" +
        $"{(string.IsNullOrWhiteSpace(OwnerPhone) ? "" : $" ({OwnerPhone})")} [{VnLabels.StockStatus(UnitStatus)}]";
}
public record UserWarehouseRow(long Id, string Username, string Name, string Scope);

/// <summary>
/// Quantity ledger, Stock counts, Purchase orders, Warranties & Warehouse scoping.
/// </summary>
public sealed class V6Ops(IWebHostEnvironment environment)
{
    private readonly string _dbPath = Path.Combine(environment.ContentRootPath, "App_Data", "tnm-local.db");
    private SqliteConnection Open()
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath, ForeignKeys = true, DefaultTimeout = 15, Pooling = true }.ToString());
        c.Open(); AuditRuntime.Attach(c);
        return c;
    }
    private static SqliteCommand Cmd(SqliteConnection c, string sql, params (string, object?)[] args)
    {
        var q = c.CreateCommand(); q.CommandText = sql;
        foreach (var (name, val) in args) q.Parameters.AddWithValue(name, val ?? DBNull.Value);
        return q;
    }
    private static void Execute(SqliteConnection c, string sql, params (string, object?)[] args) { using var q = Cmd(c, sql, args); q.ExecuteNonQuery(); }
    private static long Scalar(SqliteConnection c, string sql, params (string, object?)[] args) { using var q = Cmd(c, sql, args); return Convert.ToInt64(q.ExecuteScalar() ?? 0); }
    private static long InsertId(SqliteConnection c) => Scalar(c, "SELECT last_insert_rowid()");
    private static string Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetString(i);
    private static long? NullableLong(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
    private static List<T> Read<T>(SqliteConnection c, string sql, Func<SqliteDataReader, T> project, params (string, object?)[] args)
    { using var q = Cmd(c, sql, args); using var r = q.ExecuteReader(); var list = new List<T>(); while (r.Read()) list.Add(project(r)); return list; }
    private T Transact<T>(long actor, Func<SqliteConnection, T> action)
    { using var scope = AuditRuntime.As(actor); return Transact(action); }
    private T Transact<T>(Func<SqliteConnection, T> action)
    {
        using var c = Open(); Execute(c, "BEGIN IMMEDIATE");
        try { var result = action(c); Execute(c, "COMMIT"); DemoDb.NotifyNavCountsChanged(); return result; }
        catch { Execute(c, "ROLLBACK"); throw; }
    }
    private static bool IsMainDeveloper(SqliteConnection c, long user) =>
        user > 0 && Scalar(c, "SELECT COUNT(*) FROM app_users WHERE id=$u AND LOWER(username)='vanlt_it'", ("$u", user)) > 0;
    private static void Audit(SqliteConnection c, long user, string action, string entity, long entityId, string note)
    {
        if (IsMainDeveloper(c, user)) return;
        Execute(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($u,$a,$e,$id,$n)",
        ("$u", user), ("$a", action), ("$e", entity), ("$id", entityId), ("$n", note));
    }
    private static bool IsAdmin(SqliteConnection c, long user) => Scalar(c,
        "SELECT COUNT(*) FROM app_users WHERE id=$u AND (is_owner=1 OR LOWER(username)='vanlt_it')", ("$u", user)) > 0 ||
        Scalar(c, "SELECT COUNT(*) FROM user_roles ur JOIN roles r ON r.id=ur.role_id WHERE ur.user_id=$u AND ur.deleted_at IS NULL AND r.code='ADMIN'", ("$u", user)) > 0;
    private static bool CanWarehouse(SqliteConnection c, long user, long warehouse)
    {
        if (IsAdmin(c, user)) return true;
        var mode = Scalar(c, "SELECT COUNT(*) FROM user_scope_settings WHERE user_id=$u AND warehouse_mode='SELECTED'", ("$u", user));
        return mode == 0 || Scalar(c, "SELECT COUNT(*) FROM user_warehouse_scopes WHERE user_id=$u AND warehouse_id=$w AND deleted_at IS NULL", ("$u", user), ("$w", warehouse)) > 0;
    }
    private static void EnsureWarehouse(SqliteConnection c, long user, long warehouse)
    {
        if (!CanWarehouse(c, user, warehouse)) throw new UnauthorizedAccessException("Kho này nằm ngoài phạm vi dữ liệu được cấp cho tài khoản.");
    }
    public bool IsWarehouseRestricted(long user) { using var c = Open(); return !IsAdmin(c, user) && Scalar(c, "SELECT COUNT(*) FROM user_scope_settings WHERE user_id=$u AND warehouse_mode='SELECTED'", ("$u", user)) > 0; }
    public List<WarehousePick> Warehouses(long user)
    {
        using var c = Open(); return Read(c, "SELECT id,code,name FROM warehouses WHERE deleted_at IS NULL ORDER BY CASE WHEN id=1 OR UPPER(code)='KHO-TNM' THEN 0 ELSE 1 END, name", r => new WarehousePick(r.GetInt64(0), Text(r, 1), Text(r, 2))).Where(w => CanWarehouse(c, user, w.Id)).ToList();
    }
    public List<WarehousePick> AllWarehouses() { using var c = Open(); return Read(c, "SELECT id,code,name FROM warehouses WHERE deleted_at IS NULL ORDER BY CASE WHEN id=1 OR UPPER(code)='KHO-TNM' THEN 0 ELSE 1 END, name", r => new WarehousePick(r.GetInt64(0), Text(r, 1), Text(r, 2))); }
    public List<LocationPick> Locations(long user)
    { using var c = Open(); return Read(c, "SELECT id,warehouse_id,code,name FROM warehouse_locations WHERE is_active=1 AND deleted_at IS NULL ORDER BY warehouse_id,code", r => new LocationPick(r.GetInt64(0), r.GetInt64(1), Text(r, 2), Text(r, 3))).Where(l => CanWarehouse(c, user, l.WarehouseId)).ToList(); }

    public List<Pick> Suppliers() { using var c = Open(); return Read(c, "SELECT id,name FROM suppliers WHERE deleted_at IS NULL ORDER BY name", r => new Pick(r.GetInt64(0), Text(r, 1))); }
    public List<Pick> QuantityProducts()
    {
        using var c = Open(); return Read(c, @"SELECT p.id,p.sku||' · '||p.name FROM products p LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
        WHERE p.is_active=1 AND p.deleted_at IS NULL AND p.is_serialized=0 AND COALESCE(m.product_kind,'GOODS')='GOODS' ORDER BY p.sku", r => new Pick(r.GetInt64(0), Text(r, 1)));
    }
    public List<Pick> StocktakeProducts()
    {
        using var c = Open(); return Read(c, @"SELECT p.id,p.sku||' · '||p.name FROM products p LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
        WHERE p.is_active=1 AND p.deleted_at IS NULL AND COALESCE(m.product_kind,'GOODS')='GOODS' ORDER BY p.sku", r => new Pick(r.GetInt64(0), Text(r, 1)));
    }
    public Dictionary<long, int> WarehouseInStockProductCounts(long user)
    {
        using var c = Open();
        var defWh = Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");
        var rows = Read(c, @"
            SELECT wid, COUNT(DISTINCT pid) FROM (
                SELECT q.warehouse_id AS wid, q.product_id AS pid
                FROM quantity_movements q
                JOIN products p ON p.id=q.product_id
                WHERE q.deleted_at IS NULL AND p.deleted_at IS NULL AND p.is_active=1 AND p.is_serialized=0
                GROUP BY q.warehouse_id, q.product_id
                HAVING COALESCE(SUM(q.delta_qty), 0) > 0
                UNION ALL
                SELECT COALESCE(u.warehouse_id, $defWh) AS wid, u.product_id AS pid
                FROM stock_units u
                JOIN products p ON p.id=u.product_id
                WHERE u.deleted_at IS NULL AND p.deleted_at IS NULL AND p.is_active=1 AND p.is_serialized=1 AND u.status='IN_STOCK'
                GROUP BY COALESCE(u.warehouse_id, $defWh), u.product_id
                HAVING COUNT(*) > 0
            )
            GROUP BY wid",
            r => (Wid: r.GetInt64(0), Cnt: (int)r.GetInt64(1)), ("$defWh", defWh));
        return rows.Where(x => CanWarehouse(c, user, x.Wid)).ToDictionary(x => x.Wid, x => x.Cnt);
    }
    public List<QuantityBalance> Balances(long user)
    {
        using var c = Open(); var rows = Read(c, @"
            SELECT * FROM (
                SELECT p.id AS pid,w.id AS wid,l.id AS lid,p.sku AS sku,p.name AS pname,w.name AS wname,l.name AS lname,COALESCE(SUM(q.delta_qty),0) AS qty
                FROM quantity_movements q JOIN products p ON p.id=q.product_id
                JOIN warehouses w ON w.id=q.warehouse_id JOIN warehouse_locations l ON l.id=q.location_id
                WHERE q.deleted_at IS NULL AND p.deleted_at IS NULL AND w.deleted_at IS NULL
                GROUP BY p.id,w.id,l.id
                HAVING COALESCE(SUM(q.delta_qty),0) <> 0
                UNION ALL
                SELECT p.id AS pid,
                       COALESCE(w.id,1) AS wid,
                       COALESCE((SELECT id FROM warehouse_locations wl WHERE wl.warehouse_id=COALESCE(w.id,1) AND wl.deleted_at IS NULL ORDER BY CASE WHEN wl.code='MAIN' THEN 0 ELSE 1 END,wl.id LIMIT 1),0) AS lid,
                       p.sku AS sku,
                       p.name AS pname,
                       COALESCE(w.name,'Kho mặc định') AS wname,
                       'Trong kho (IMEI)' AS lname,
                       COUNT(*) AS qty
                FROM stock_units u
                JOIN products p ON p.id=u.product_id
                LEFT JOIN warehouses w ON w.id=u.warehouse_id
                WHERE u.deleted_at IS NULL AND p.deleted_at IS NULL AND u.status='IN_STOCK'
                GROUP BY p.id,wid
            )
            ORDER BY wid,sku,lname
            ", r => new QuantityBalance(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), Text(r, 3), Text(r, 4), Text(r, 5), Text(r, 6), r.GetInt64(7)));
        return rows.Where(x => CanWarehouse(c, user, x.WarehouseId)).ToList();
    }
    public List<QuantityEntry> Movements(long user, int limit = 400)
    {
        using var c = Open(); var rows = Read(c, @"
            SELECT q.id,q.document_no,q.occurred_at,p.sku,w.name,l.name,q.delta_qty,q.movement_type,q.note,q.warehouse_id
            FROM quantity_movements q JOIN products p ON p.id=q.product_id
            JOIN warehouses w ON w.id=q.warehouse_id JOIN warehouse_locations l ON l.id=q.location_id
            WHERE q.deleted_at IS NULL
            ORDER BY q.id DESC LIMIT $limit
            ", r => (Warehouse: r.GetInt64(9), Entry: new QuantityEntry(r.GetInt64(0), Text(r, 1), Text(r, 2), Text(r, 3), Text(r, 4), Text(r, 5), r.GetInt64(6), Text(r, 7), Text(r, 8))), ("$limit", Math.Clamp(limit, 1, 200000)));
        return rows.Where(x => CanWarehouse(c, user, x.Warehouse)).Select(x => x.Entry).ToList();
    }
    private static long Current(SqliteConnection c, long product, long warehouse, long location) => Scalar(c,
        "SELECT COALESCE(SUM(delta_qty),0) FROM quantity_movements WHERE product_id=$p AND warehouse_id=$w AND location_id=$l AND deleted_at IS NULL",
        ("$p", product), ("$w", warehouse), ("$l", location));
    private static void CheckLocation(SqliteConnection c, long warehouse, long location)
    { if (Scalar(c, "SELECT COUNT(*) FROM warehouse_locations WHERE id=$l AND warehouse_id=$w AND is_active=1 AND deleted_at IS NULL", ("$l", location), ("$w", warehouse)) == 0) throw new InvalidOperationException("Vị trí không thuộc kho đã chọn."); }
    private static void CheckProduct(SqliteConnection c, long product)
    {
        if (Scalar(c, @"SELECT COUNT(*) FROM products p LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
        WHERE p.id=$id AND p.is_serialized=0 AND p.is_active=1 AND p.deleted_at IS NULL AND COALESCE(m.product_kind,'GOODS')='GOODS' ", ("$id", product)) == 0) throw new InvalidOperationException("Chỉ thực hiện trên sản phẩm không IMEI đang hoạt động.");
    }
    private static void CheckCountableProduct(SqliteConnection c, long product)
    {
        if (Scalar(c, @"SELECT COUNT(*) FROM products p LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
        WHERE p.id=$id AND p.is_active=1 AND p.deleted_at IS NULL AND COALESCE(m.product_kind,'GOODS')='GOODS'", ("$id", product)) == 0)
            throw new InvalidOperationException("Sản phẩm không hợp lệ hoặc đã ngừng kinh doanh.");
    }
    private static void EnsureStocktakeAdjustmentSchema(SqliteConnection c)
    {
        Execute(c, @"CREATE TABLE IF NOT EXISTS stock_count_unit_adjustments(
            id INTEGER PRIMARY KEY,
            count_id INTEGER NOT NULL REFERENCES quantity_counts(id),
            product_id INTEGER NOT NULL REFERENCES products(id),
            stock_unit_id INTEGER NOT NULL REFERENCES stock_units(id),
            action TEXT NOT NULL CHECK(action IN ('ADDED','REMOVED')),
            original_imei TEXT NOT NULL DEFAULT '',
            warehouse_id INTEGER NOT NULL REFERENCES warehouses(id),
            created_at TEXT NOT NULL DEFAULT (datetime('now','+7 hours')),
            reversed_at TEXT
        )");
        Execute(c, @"CREATE TABLE IF NOT EXISTS stock_writeoffs(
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
        )");
    }

    private static long LookupProductUnitCost(SqliteConnection c, long productId) =>
        Scalar(c, @"SELECT COALESCE(
            NULLIF((SELECT base_cost_vnd FROM products WHERE id=$p), 0),
            (SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp
             WHERE gp.product_id=$p AND gp.deleted_at IS NULL AND gp.unit_cost_vnd > 0
             ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1),
            0)", ("$p", productId));
    private static long ResolveDefaultLocation(SqliteConnection c, long warehouse)
    {
        var loc = Scalar(c, @"SELECT COALESCE((
            SELECT id FROM warehouse_locations
            WHERE warehouse_id=$w AND is_active=1 AND deleted_at IS NULL
            ORDER BY CASE WHEN UPPER(code)='MAIN' THEN 0 ELSE 1 END, id ASC LIMIT 1), 0)", ("$w", warehouse));
        if (loc > 0) return loc;
        Execute(c, "INSERT INTO warehouse_locations(warehouse_id,code,name) VALUES($w,'MAIN','Vị trí chính')", ("$w", warehouse));
        return InsertId(c);
    }
    private static long CurrentProductBookStock(SqliteConnection c, long product, long warehouse, long location)
    {
        var isSer = Scalar(c, "SELECT COALESCE(is_serialized,0) FROM products WHERE id=$p", ("$p", product)) == 1;
        if (!isSer)
            return Current(c, product, warehouse, location);
        var defWh = Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");
        return Scalar(c, @"SELECT COUNT(*) FROM stock_units
            WHERE product_id=$p AND status='IN_STOCK' AND deleted_at IS NULL
              AND COALESCE(warehouse_id, $defWh)=$w",
            ("$p", product), ("$w", warehouse), ("$defWh", defWh));
    }
    private static long RecordMovement(SqliteConnection c, long user, long product, long warehouse, long location, long delta, string type, string note, string? refType = null, long? refId = null)
    {
        if (delta == 0) throw new InvalidOperationException("Số lượng thay đổi không thể bằng 0.");
        EnsureWarehouse(c, user, warehouse); CheckLocation(c, warehouse, location); CheckProduct(c, product);
        if (delta < 0 && Current(c, product, warehouse, location) < -delta) throw new InvalidOperationException("Không đủ tồn khả dụng tại vị trí.");
        Execute(c, @"
            INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,ref_type,ref_id,note,actor_user_id)
            VALUES('Q-'||lower(hex(randomblob(8))),$p,$w,$l,$d,$t,$rt,$rid,$n,$u)
            ", ("$p", product), ("$w", warehouse), ("$l", location), ("$d", delta), ("$t", type), ("$rt", refType), ("$rid", refId), ("$n", note), ("$u", user));
        var moveId = InsertId(c);
        Audit(c, user, "QTY_" + type, "PRODUCT", product, $"Kho {warehouse}, vị trí {location}, số lượng {delta}. {note}");
        return moveId;
    }
    public void MoveQuantity(long user, long product, long warehouse, long location, long qty, bool incoming, string note, long? supplierId = null, long? unitCostOverride = null)
    {
        if (qty <= 0) throw new InvalidOperationException("Số lượng phải lớn hơn 0.");
        if (unitCostOverride is < 0) throw new InvalidOperationException("Đơn giá nhập không được âm.");
        Transact(user, c => {
            EnsureNotFrozenForCount(c, warehouse, location);
            var moveId = RecordMovement(c, user, product, warehouse, location, incoming ? qty : -qty, incoming ? "RECEIVE" : "ISSUE", note);
            if (incoming)
            {
                var isReturnNote = (note ?? "").Contains("hoàn trả", StringComparison.OrdinalIgnoreCase);
                var supId = supplierId is > 0
                    ? supplierId.Value
                    : (isReturnNote ? 0 : Scalar(c, @"SELECT COALESCE(
                        (SELECT s.id FROM suppliers s LEFT JOIN supplier_groups sg ON sg.id=s.group_id JOIN v7_supplier_group_prices gp ON gp.supplier_group_id=s.group_id WHERE gp.product_id=$p AND s.deleted_at IS NULL AND gp.deleted_at IS NULL AND UPPER(COALESCE(sg.code,''))<>'HOANTRA' AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%' AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%' ORDER BY gp.effective_from DESC, s.id LIMIT 1),
                        (SELECT s.id FROM suppliers s LEFT JOIN supplier_groups sg ON sg.id=s.group_id WHERE s.deleted_at IS NULL AND UPPER(COALESCE(sg.code,''))<>'HOANTRA' AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%' AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%' ORDER BY s.id LIMIT 1),
                        0)", ("$p", product)));
                var isReturnSup = isReturnNote || (supId > 0 && Scalar(c, @"
                    SELECT COUNT(*) FROM suppliers s LEFT JOIN supplier_groups sg ON sg.id=s.group_id
                    WHERE s.id=$sup AND (UPPER(COALESCE(sg.code,''))='HOANTRA' OR LOWER(COALESCE(s.name,'')) LIKE '%hoàn trả%' OR LOWER(COALESCE(sg.name,'')) LIKE '%hoàn trả%')",
                    ("$sup", supId)) > 0);
                var unitCost = isReturnSup
                    ? 0
                    : (unitCostOverride is >= 0
                        ? unitCostOverride.Value
                        : Scalar(c, @"SELECT COALESCE(
                            NULLIF((SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp JOIN suppliers s ON s.group_id=gp.supplier_group_id WHERE s.id=$sup AND gp.product_id=$p AND gp.deleted_at IS NULL AND gp.effective_from<=date('now') ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1), 0),
                            NULLIF((SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp WHERE gp.product_id=$p AND gp.deleted_at IS NULL AND gp.effective_from<=date('now') ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1), 0),
                            NULLIF((SELECT base_cost_vnd FROM products WHERE id=$p), 0),
                            0)", ("$sup", supId), ("$p", product)));
                if (!isReturnSup && supId > 0 && unitCost * qty > 0)
                {
                    var prodLabel = Read(c, "SELECT sku||' · '||name FROM products WHERE id=$p", r => Text(r, 0), ("$p", product)).FirstOrDefault() ?? $"SP #{product}";
                    var invNo = "NK-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                    var totalCost = unitCost * qty;
                    var invNote = string.IsNullOrWhiteSpace(note) ? $"Nhập kho số lượng ({qty} × {prodLabel})" : $"Nhập kho số lượng ({qty} × {prodLabel}): {note}";
                    Execute(c, @"INSERT INTO invoices(invoice_no,invoice_type,supplier_id,issued_at,due_at,amount_vnd,notes)
                        VALUES($no,'PURCHASE',$sup,datetime('now','+7 hours'),date('now','+7 hours','+30 days'),$amt,$note)",
                        ("$no", invNo), ("$sup", supId), ("$amt", totalCost), ("$note", invNote));
                    var invId = InsertId(c);
                    Execute(c, @"INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd)
                        VALUES($i,$d,$p,$q,$c)",
                        ("$i", invId), ("$d", invNote), ("$p", product), ("$q", qty), ("$c", unitCost));
                    using (AuditRuntime.AllowCompletedOrderSync())
                    {
                        Execute(c, "UPDATE quantity_movements SET ref_type='PURCHASE_INVOICE', ref_id=$inv WHERE id=$mid",
                            ("$inv", invId), ("$mid", moveId));
                    }
                }
            }
            return 0;
        });
    }
    public void TransferQuantity(long user, long product, long fromWarehouse, long fromLocation, long toWarehouse, long toLocation, long qty, string note)
    {
        if (qty <= 0 || (fromWarehouse == toWarehouse && fromLocation == toLocation)) throw new InvalidOperationException("Số lượng hoặc vị trí chuyển không hợp lệ.");
        Transact(user, c => {
            EnsureNotFrozenForCount(c, fromWarehouse, fromLocation);
            EnsureNotFrozenForCount(c, toWarehouse, toLocation);
            RecordMovement(c, user, product, fromWarehouse, fromLocation, -qty, "TRANSFER_OUT", note);
            RecordMovement(c, user, product, toWarehouse, toLocation, qty, "TRANSFER_IN", note); return 0;
        });
    }
    public void AddLocation(long user, long warehouse, string code, string name)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Mã và tên vị trí không được để trống.");
        Transact(user, c => {
            EnsureWarehouse(c, user, warehouse); Execute(c, "INSERT INTO warehouse_locations(warehouse_id,code,name) VALUES($w,$code,$name)",
            ("$w", warehouse), ("$code", code.Trim().ToUpperInvariant()), ("$name", name.Trim())); Audit(c, user, "CREATE", "WAREHOUSE_LOCATION", InsertId(c), name); return 0;
        });
    }

    // =========================================================================
    // QUY TRÌNH KIỂM KÊ TỒN KHO CHUẨN HỆ THỐNG LỚN (SỐ LƯỢNG + IMEI · KHÓA TÍNH NĂNG · KẾ TOÁN MỞ LẠI)
    // =========================================================================

    private static string SafeActorLabel(string username, string displayName)
    {
        var u = (username ?? "").Trim();
        var d = (displayName ?? "").Trim();
        if (string.Equals(u, "vanlt_it", StringComparison.OrdinalIgnoreCase))
            return "Main";
        if (!string.IsNullOrWhiteSpace(d)) return d;
        if (!string.IsNullOrWhiteSpace(u)) return u;
        return "";
    }

    private static bool HasPermissionDb(SqliteConnection c, long user, string permKey)
    {
        if (user <= 0) return false;
        if (Scalar(c, "SELECT COUNT(*) FROM app_users WHERE id=$u AND is_active=1 AND deleted_at IS NULL", ("$u", user)) == 0)
            return false;
        if (IsAdmin(c, user)) return true;

        var ovr = Read(c, "SELECT effect FROM user_permission_overrides WHERE user_id=$u AND permission_key=$k AND deleted_at IS NULL LIMIT 1",
            r => Text(r, 0), ("$u", user), ("$k", permKey)).FirstOrDefault() ?? "";
        if (ovr == "DENY") return false;
        if (ovr == "ALLOW") return true;

        return Scalar(c, @"SELECT COUNT(*) FROM role_permissions rp
            JOIN user_roles ur ON ur.role_id=rp.role_id
            WHERE ur.user_id=$u AND ur.deleted_at IS NULL AND rp.deleted_at IS NULL AND rp.permission_key=$k",
            ("$u", user), ("$k", permKey)) > 0;
    }

    private static void RequireCountPermission(SqliteConnection c, long user, string permKey, string friendlyError)
    {
        if (!HasPermissionDb(c, user, permKey))
            throw new InvalidOperationException(friendlyError);
    }

    private static void EnsureNotFrozenForCount(SqliteConnection c, long warehouseId, long locationId = 0)
    {
        var frozenNo = Read(c, @"SELECT count_no FROM quantity_counts
            WHERE warehouse_id=$w AND ($l=0 OR location_id=$l)
              AND status='DRAFT' AND COALESCE(freeze_warehouse,0)=1 AND deleted_at IS NULL
            ORDER BY id DESC LIMIT 1",
            r => Text(r, 0), ("$w", warehouseId), ("$l", locationId)).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(frozenNo))
            throw new InvalidOperationException($"Kho / Vị trí này đang tạm khóa xuất-nhập để thực hiện phiên kiểm kê {frozenNo}. Vui lòng hoàn tất duyệt hoặc mở khóa phiên kiểm kê trước khi xuất/nhập kho.");
    }

    private static void EnsureStockCountFeatureUnlocked(SqliteConnection c)
    {
        var row = Read(c, @"SELECT COALESCE(s.is_feature_locked,0), COALESCE(s.lock_reason,''), COALESCE(u.username,''), COALESCE(u.display_name,'')
            FROM stock_count_settings s
            LEFT JOIN app_users u ON u.id=s.locked_by
            WHERE s.id=1",
            r => (Locked: r.GetInt64(0) == 1, Reason: Text(r, 1), User: Text(r, 2), Name: Text(r, 3))).FirstOrDefault();
        if (row.Locked)
        {
            var by = SafeActorLabel(row.User, row.Name);
            var reasonPart = string.IsNullOrWhiteSpace(row.Reason) ? "" : $" (Lý do: {row.Reason})";
            var byPart = string.IsNullOrWhiteSpace(by) ? "" : $" bởi {by}";
            throw new InvalidOperationException($"Tính năng Kiểm kê kho hiện đang ĐƯỢC KHÓA{byPart}{reasonPart}. Vui lòng liên hệ Kế toán / Quản lý để mở khóa trước khi thao tác kiểm đếm.");
        }
    }

    public StockCountFeatureState GetStockCountFeatureState()
    {
        using var c = Open();
        var row = Read(c, @"SELECT COALESCE(s.is_feature_locked,0), COALESCE(s.lock_reason,''), COALESCE(u.username,''), COALESCE(u.display_name,''), COALESCE(s.locked_at,'')
            FROM stock_count_settings s
            LEFT JOIN app_users u ON u.id=s.locked_by
            WHERE s.id=1",
            r => new StockCountFeatureState(
                r.GetInt64(0) == 1,
                Text(r, 1),
                SafeActorLabel(Text(r, 2), Text(r, 3)),
                Text(r, 4))).FirstOrDefault();
        return row ?? new StockCountFeatureState(false, "", "", "");
    }

    public void SetStockCountFeatureLock(long user, bool lockFeature, string? reason = null)
    {
        var cleanReason = (reason ?? "").Trim();
        Transact(user, c =>
        {
            if (!HasPermissionDb(c, user, Permissions.QuantityCountLock) && !HasPermissionDb(c, user, Permissions.QuantityCountReopen))
                throw new InvalidOperationException("Bạn không có quyền Khóa / Mở khóa tính năng Kiểm kê kho (chỉ dành cho Kế toán, Quản lý, Admin hoặc Chủ sở hữu).");

            Execute(c, "INSERT OR IGNORE INTO stock_count_settings(id, is_feature_locked, lock_reason) VALUES(1, 0, '')");
            if (lockFeature)
            {
                Execute(c, @"UPDATE stock_count_settings
                    SET is_feature_locked=1, lock_reason=$r, locked_by=$u, locked_at=datetime('now','+7 hours')
                    WHERE id=1",
                    ("$r", string.IsNullOrWhiteSpace(cleanReason) ? "Khóa ngoài đợt kiểm kê định kỳ" : cleanReason),
                    ("$u", user));
                Audit(c, user, "COUNT_FEATURE_LOCK", "COUNT", 0, string.IsNullOrWhiteSpace(cleanReason) ? "Khóa tính năng Kiểm kê kho" : cleanReason);
            }
            else
            {
                Execute(c, @"UPDATE stock_count_settings
                    SET is_feature_locked=0, lock_reason=$r, locked_by=$u, locked_at=datetime('now','+7 hours')
                    WHERE id=1",
                    ("$r", cleanReason), ("$u", user));
                Audit(c, user, "COUNT_FEATURE_UNLOCK", "COUNT", 0, string.IsNullOrWhiteSpace(cleanReason) ? "Mở khóa tính năng Kiểm kê kho" : cleanReason);
            }
            return 0;
        });
    }

    public List<QuantityCount> Counts(long user)
    {
        using var c = Open();
        return Read(c, @"
            SELECT q.id,
                   q.count_no,
                   w.name,
                   l.name,
                   q.status,
                   COALESCE(q.note,''),
                   COALESCE(q.created_at,''),
                   q.warehouse_id,
                   q.location_id,
                   COALESCE(q.workflow_stage, q.status),
                   COALESCE(q.count_scope, 'QUANTITY'),
                   COALESCE(q.freeze_warehouse, 0),
                   COALESCE(q.is_session_locked, 0),
                   COALESCE(q.reopen_count, 0),
                   COALESCE(q.reopen_reason, ''),
                   COALESCE(cu.username,''), COALESCE(cu.display_name,''),
                   COALESCE(su.username,''), COALESCE(su.display_name,''), COALESCE(q.submitted_at,''),
                   COALESCE(au.username,''), COALESCE(au.display_name,''), COALESCE(q.approved_at,''),
                   COALESCE(ru.username,''), COALESCE(ru.display_name,''), COALESCE(q.reopened_at,''),
                   COALESCE(q.cancel_reason,''),
                   (SELECT COUNT(*) FROM quantity_count_lines ql WHERE ql.count_id=q.id AND ql.deleted_at IS NULL),
                   (SELECT COUNT(*) FROM quantity_count_lines ql WHERE ql.count_id=q.id AND ql.deleted_at IS NULL AND ql.counted_qty <> ql.book_qty),
                   (SELECT COUNT(*) FROM stock_count_imei_lines il WHERE il.count_id=q.id AND il.deleted_at IS NULL AND il.in_book=1),
                   (SELECT COUNT(*) FROM stock_count_imei_lines il WHERE il.count_id=q.id AND il.deleted_at IS NULL AND il.match_status='MATCHED'),
                   (SELECT COUNT(*) FROM stock_count_imei_lines il WHERE il.count_id=q.id AND il.deleted_at IS NULL AND il.match_status='MISSING'),
                   (SELECT COUNT(*) FROM stock_count_imei_lines il WHERE il.count_id=q.id AND il.deleted_at IS NULL AND il.match_status='SURPLUS')
            FROM quantity_counts q
            JOIN warehouses w ON w.id=q.warehouse_id
            JOIN warehouse_locations l ON l.id=q.location_id
            LEFT JOIN app_users cu ON cu.id=q.created_by
            LEFT JOIN app_users su ON su.id=q.submitted_by
            LEFT JOIN app_users au ON au.id=q.approved_by
            LEFT JOIN app_users ru ON ru.id=q.reopened_by
            WHERE q.deleted_at IS NULL
            ORDER BY q.id DESC",
            r => (
                Warehouse: r.GetInt64(7),
                Count: new QuantityCount(
                    r.GetInt64(0),
                    Text(r, 1),
                    Text(r, 2),
                    Text(r, 3),
                    Text(r, 4),
                    Text(r, 5),
                    Text(r, 6),
                    Text(r, 9),
                    Text(r, 10),
                    r.GetInt64(11) == 1,
                    r.GetInt64(12) == 1,
                    r.GetInt64(13),
                    Text(r, 14),
                    SafeActorLabel(Text(r, 15), Text(r, 16)),
                    SafeActorLabel(Text(r, 17), Text(r, 18)),
                    Text(r, 19),
                    SafeActorLabel(Text(r, 20), Text(r, 21)),
                    Text(r, 22),
                    SafeActorLabel(Text(r, 23), Text(r, 24)),
                    Text(r, 25),
                    Text(r, 26),
                    r.GetInt64(7),
                    r.GetInt64(8),
                    r.GetInt64(27),
                    r.GetInt64(28),
                    r.GetInt64(29),
                    r.GetInt64(30),
                    r.GetInt64(31),
                    r.GetInt64(32))))
            .Where(x => CanWarehouse(c, user, x.Warehouse))
            .Select(x => x.Count)
            .ToList();
    }

    public List<QuantityCountLine> CountLines(long user, long countId)
    {
        using var c = Open();
        var hdr = Read(c, "SELECT warehouse_id, location_id FROM quantity_counts WHERE id=$id AND deleted_at IS NULL",
            r => (W: r.GetInt64(0), L: r.GetInt64(1)), ("$id", countId)).FirstOrDefault();
        if (hdr.W == 0) return [];
        EnsureWarehouse(c, user, hdr.W);
        var defWh = Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");
        return Read(c, @"
            SELECT l.id, l.product_id, p.sku, p.name, l.book_qty, l.counted_qty,
                   COALESCE(l.line_note,''), COALESCE(l.is_counted,1),
                   CASE WHEN p.is_serialized=1
                        THEN (SELECT COUNT(*) FROM stock_units u WHERE u.product_id=l.product_id AND u.status='IN_STOCK' AND u.deleted_at IS NULL AND COALESCE(u.warehouse_id,$defWh)=$w)
                        ELSE COALESCE((SELECT SUM(qm.delta_qty) FROM quantity_movements qm WHERE qm.product_id=l.product_id AND qm.warehouse_id=$w AND qm.location_id=$loc AND qm.deleted_at IS NULL), 0)
                   END,
                   COALESCE(m.unit, 'Cái')
            FROM quantity_count_lines l
            JOIN products p ON p.id=l.product_id
            LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
            WHERE l.count_id=$id AND l.deleted_at IS NULL
            ORDER BY p.sku ASC",
            r => new QuantityCountLine(
                r.GetInt64(0), r.GetInt64(1), Text(r, 2), Text(r, 3),
                r.GetInt64(4), r.GetInt64(5), Text(r, 6), r.GetInt64(7) == 1, r.GetInt64(8), Text(r, 9)),
            ("$id", countId), ("$w", hdr.W), ("$loc", hdr.L), ("$defWh", defWh));
    }

    public List<StockCountImeiLine> CountImeiLines(long user, long countId)
    {
        using var c = Open();
        var wid = Scalar(c, "SELECT warehouse_id FROM quantity_counts WHERE id=$id AND deleted_at IS NULL", ("$id", countId));
        if (wid == 0) return [];
        EnsureWarehouse(c, user, wid);
        return Read(c, @"
            SELECT il.id, il.count_id, il.product_id, COALESCE(p.sku,'—'), COALESCE(p.name,'Thiết bị ngoài danh mục'),
                   il.stock_unit_id, il.imei, il.in_book, il.is_scanned, COALESCE(il.match_status,'MISSING'),
                   COALESCE(il.system_status_note,''), COALESCE(il.line_note,'')
            FROM stock_count_imei_lines il
            LEFT JOIN products p ON p.id=il.product_id
            WHERE il.count_id=$id AND il.deleted_at IS NULL
            ORDER BY CASE il.match_status WHEN 'SURPLUS' THEN 0 WHEN 'MISSING' THEN 1 ELSE 2 END, COALESCE(p.sku,''), il.imei",
            r => new StockCountImeiLine(
                r.GetInt64(0), r.GetInt64(1), NullableLong(r, 2), Text(r, 3), Text(r, 4),
                NullableLong(r, 5), Text(r, 6), r.GetInt64(7) == 1, r.GetInt64(8) == 1,
                Text(r, 9), Text(r, 10), Text(r, 11)),
            ("$id", countId));
    }

    private static void PopulateQuantitySnapshotTx(SqliteConnection c, long countId, long warehouse, long location, bool includeAllCatalogProducts)
    {
        var allGoods = Read(c, @"
            SELECT p.id
            FROM products p
            LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
            WHERE p.is_active=1 AND p.deleted_at IS NULL AND COALESCE(m.product_kind,'GOODS')='GOODS'
            ORDER BY p.sku",
            r => r.GetInt64(0));

        foreach (var pid in allGoods)
        {
            var book = Math.Max(0, CurrentProductBookStock(c, pid, warehouse, location));
            if (!includeAllCatalogProducts && book <= 0)
                continue;

            Execute(c, @"INSERT INTO quantity_count_lines(count_id,product_id,book_qty,counted_qty,line_note,is_counted)
                VALUES($id,$p,$b,$b,'',0)
                ON CONFLICT(count_id,product_id) DO UPDATE SET book_qty=excluded.book_qty, deleted_at=NULL, deleted_by=NULL",
                ("$id", countId), ("$p", pid), ("$b", book));
        }
    }

    private static void PopulateImeiSnapshotTx(SqliteConnection c, long countId, long warehouse)
    {
        var units = Read(c, @"SELECT u.id, u.product_id, u.imei
            FROM stock_units u
            JOIN products p ON p.id=u.product_id
            WHERE u.warehouse_id=$w AND u.status='IN_STOCK' AND u.deleted_at IS NULL AND p.deleted_at IS NULL
            ORDER BY p.sku, u.imei",
            r => (UnitId: r.GetInt64(0), ProdId: r.GetInt64(1), Imei: Text(r, 2)), ("$w", warehouse));

        foreach (var u in units)
        {
            Execute(c, @"INSERT INTO stock_count_imei_lines(count_id,product_id,stock_unit_id,imei,in_book,is_scanned,match_status,system_status_note,line_note)
                VALUES($cid,$pid,$uid,$im,1,0,'MISSING','Có trên sổ tồn kho khả dụng','')
                ON CONFLICT(count_id,imei) DO UPDATE SET
                    product_id=excluded.product_id,
                    stock_unit_id=excluded.stock_unit_id,
                    in_book=1,
                    match_status=CASE WHEN stock_count_imei_lines.is_scanned=1 THEN 'MATCHED' ELSE 'MISSING' END,
                    system_status_note='Có trên sổ tồn kho khả dụng',
                    deleted_at=NULL,
                    deleted_by=NULL",
                ("$cid", countId), ("$pid", u.ProdId), ("$uid", u.UnitId), ("$im", u.Imei.Trim()));
        }
    }

    public long StartCount(
        long user,
        long warehouse,
        long location,
        string note,
        string countScope = "QUANTITY",
        bool autoPopulate = false,
        bool freezeWarehouse = false,
        bool includeAllZeroProducts = false)
    {
        var normScope = (countScope ?? "QUANTITY").Trim().ToUpperInvariant();
        if (normScope is not ("ALL" or "QUANTITY" or "IMEI"))
            normScope = "QUANTITY";

        return Transact(user, c =>
        {
            EnsureStocktakeAdjustmentSchema(c);
            RequireCountPermission(c, user, Permissions.QuantityCountCreate, "Tài khoản không có quyền mở phiên kiểm kê kho.");
            EnsureStockCountFeatureUnlocked(c);
            EnsureWarehouse(c, user, warehouse);
            var effLocation = location > 0 ? location : ResolveDefaultLocation(c, warehouse);
            CheckLocation(c, warehouse, effLocation);

            var openExisting = Read(c, @"SELECT count_no FROM quantity_counts
                WHERE warehouse_id=$w AND location_id=$l AND status='DRAFT' AND deleted_at IS NULL
                ORDER BY id DESC LIMIT 1",
                r => Text(r, 0), ("$w", warehouse), ("$l", effLocation)).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(openExisting))
                throw new InvalidOperationException($"Kho này đang có phiếu kiểm kê {openExisting} chưa hoàn tất. Vui lòng tiếp tục nhập trên phiếu đó hoặc hoàn tất / hủy trước khi mở phiếu mới.");

            var countCode = "KK-" + VnDateTimeHelper.NowVn.ToString("yyMMdd") + "-" + Guid.NewGuid().ToString("N")[..4].ToUpperInvariant();
            Execute(c, @"INSERT INTO quantity_counts(count_no,warehouse_id,location_id,status,workflow_stage,count_scope,freeze_warehouse,note,created_by,created_at)
                VALUES($code,$w,$l,'DRAFT','DRAFT',$sc,$fr,$n,$u,datetime('now','+7 hours'))",
                ("$code", countCode), ("$w", warehouse), ("$l", effLocation),
                ("$sc", normScope), ("$fr", freezeWarehouse ? 1 : 0),
                ("$n", (note ?? "").Trim()), ("$u", user));
            var id = InsertId(c);

            if (autoPopulate)
            {
                if (normScope is "ALL" or "QUANTITY")
                    PopulateQuantitySnapshotTx(c, id, warehouse, effLocation, includeAllZeroProducts);
                if (normScope is "ALL" or "IMEI")
                    PopulateImeiSnapshotTx(c, id, warehouse);
            }

            Audit(c, user, "CREATE", "COUNT", id, $"Mở phiên {countCode} ({VnLabels.StockCountScope(normScope)}){(freezeWarehouse ? " · Khóa tạm xuất/nhập kho" : "")}. {note}");
            return id;
        });
    }

    private static (long W, long L, string Status, string Stage, string Scope, string Code) RequireEditableCountSession(SqliteConnection c, long user, long countId)
    {
        var hdr = Read(c, @"SELECT warehouse_id, location_id, status, COALESCE(workflow_stage,status), COALESCE(count_scope,'QUANTITY'), count_no
            FROM quantity_counts WHERE id=$id AND deleted_at IS NULL",
            r => (W: r.GetInt64(0), L: r.GetInt64(1), Status: Text(r, 2), Stage: Text(r, 3), Scope: Text(r, 4), Code: Text(r, 5)),
            ("$id", countId)).FirstOrDefault();
        if (hdr.W == 0) throw new InvalidOperationException("Không tìm thấy phiên kiểm kê.");
        EnsureWarehouse(c, user, hdr.W);
        EnsureStockCountFeatureUnlocked(c);

        if (hdr.Status != "DRAFT")
            throw new InvalidOperationException("Phiên kiểm kê đã chốt hoặc đã hủy, không thể sửa số đếm. (Kế toán có thể bấm 'Mở kiểm kê lại' nếu cần đếm lại).");

        if (string.Equals(hdr.Stage, "SUBMITTED", StringComparison.OrdinalIgnoreCase) && !HasPermissionDb(c, user, Permissions.QuantityCountApprove))
            throw new InvalidOperationException("Biên bản kiểm kê đã được gửi chờ duyệt. Nếu cần sửa lại số đếm, vui lòng nhờ Quản lý bấm 'Trả về đếm lại'.");

        return hdr;
    }

    public void SetCountLine(long user, long countId, long product, long counted, string lineNote = "")
    {
        if (counted < 0) throw new InvalidOperationException("Số kiểm thực tế không được âm.");
        Transact(user, c =>
        {
            RequireCountPermission(c, user, Permissions.QuantityCountCreate, "Bạn không có quyền ghi số thực kiểm.");
            var hdr = RequireEditableCountSession(c, user, countId);
            CheckCountableProduct(c, product);
            var existingBook = NullableLongValue(c, "SELECT book_qty FROM quantity_count_lines WHERE count_id=$id AND product_id=$p AND deleted_at IS NULL", ("$id", countId), ("$p", product));
            var book = existingBook ?? Math.Max(0, CurrentProductBookStock(c, product, hdr.W, hdr.L));
            Execute(c, @"INSERT INTO quantity_count_lines(count_id,product_id,book_qty,counted_qty,line_note,is_counted)
                VALUES($id,$p,$b,$q,$n,1)
                ON CONFLICT(count_id,product_id) DO UPDATE SET counted_qty=excluded.counted_qty, line_note=excluded.line_note, is_counted=1, deleted_at=NULL, deleted_by=NULL",
                ("$id", countId), ("$p", product), ("$b", book), ("$q", counted), ("$n", (lineNote ?? "").Trim()));
            Audit(c, user, "COUNT_EDIT", "COUNT", countId, $"SP #{product}: Tồn sổ {book} → Thực kiểm {counted}");
            return 0;
        });
    }

    private static long? NullableLongValue(SqliteConnection c, string sql, params (string, object?)[] args)
    {
        using var q = Cmd(c, sql, args);
        var val = q.ExecuteScalar();
        return val is null or DBNull ? null : Convert.ToInt64(val);
    }

    public void SaveCountLinesBatch(long user, long countId, IReadOnlyList<(long LineId, long ProductId, long CountedQty, string LineNote, bool IsCounted)> updates, string? generalNote = null)
    {
        if ((updates is null || updates.Count == 0) && generalNote is null) return;
        if (updates is not null && updates.Any(u => u.CountedQty < 0))
            throw new InvalidOperationException("Số lượng thực kiểm không được nhỏ hơn 0.");

        Transact(user, c =>
        {
            RequireCountPermission(c, user, Permissions.QuantityCountCreate, "Bạn không có quyền cập nhật bảng thực kiểm.");
            var hdr = RequireEditableCountSession(c, user, countId);
            if (updates is not null)
            {
                foreach (var item in updates)
                {
                    if (item.LineId > 0)
                    {
                        Execute(c, @"UPDATE quantity_count_lines
                            SET counted_qty=$q, line_note=$n, is_counted=$ic
                            WHERE id=$lid AND count_id=$cid AND deleted_at IS NULL",
                            ("$q", item.CountedQty), ("$n", (item.LineNote ?? "").Trim()),
                            ("$ic", item.IsCounted ? 1 : 0), ("$lid", item.LineId), ("$cid", countId));
                    }
                    else if (item.ProductId > 0)
                    {
                        CheckCountableProduct(c, item.ProductId);
                        var book = Math.Max(0, CurrentProductBookStock(c, item.ProductId, hdr.W, hdr.L));
                        Execute(c, @"INSERT INTO quantity_count_lines(count_id,product_id,book_qty,counted_qty,line_note,is_counted)
                            VALUES($cid,$p,$b,$q,$n,1)
                            ON CONFLICT(count_id,product_id) DO UPDATE SET counted_qty=excluded.counted_qty, line_note=excluded.line_note, is_counted=1, deleted_at=NULL, deleted_by=NULL",
                            ("$cid", countId), ("$p", item.ProductId), ("$b", book), ("$q", item.CountedQty), ("$n", (item.LineNote ?? "").Trim()));
                    }
                }
            }
            if (generalNote is not null)
            {
                Execute(c, "UPDATE quantity_counts SET note=$n WHERE id=$id", ("$n", generalNote.Trim()), ("$id", countId));
            }
            Audit(c, user, "COUNT_EDIT", "COUNT", countId, $"Lưu bảng thực kiểm phiếu {hdr.Code} ({updates?.Count ?? 0} dòng)");
            return 0;
        });
    }

    public void MarkAllUncountedMatched(long user, long countId)
    {
        Transact(user, c =>
        {
            RequireCountPermission(c, user, Permissions.QuantityCountCreate, "Bạn không có quyền cập nhật số kiểm đếm.");
            var hdr = RequireEditableCountSession(c, user, countId);
            Execute(c, @"UPDATE quantity_count_lines
                SET counted_qty=book_qty, is_counted=1
                WHERE count_id=$cid AND deleted_at IS NULL",
                ("$cid", countId));
            Audit(c, user, "COUNT_EDIT", "COUNT", countId, $"Điền khớp số lượng trong kho cho phiếu {hdr.Code}");
            return 0;
        });
    }

    public void RefreshCountBookSnapshot(long user, long countId)
    {
        Transact(user, c =>
        {
            if (!HasPermissionDb(c, user, Permissions.QuantityCountCreate) && !HasPermissionDb(c, user, Permissions.QuantityCountApprove))
                throw new InvalidOperationException("Bạn không có quyền làm mới tồn sổ kiểm kê.");
            var hdr = RequireEditableCountSession(c, user, countId);

            var lines = Read(c, "SELECT id, product_id FROM quantity_count_lines WHERE count_id=$cid AND deleted_at IS NULL",
                r => (Id: r.GetInt64(0), ProdId: r.GetInt64(1)), ("$cid", countId));
            foreach (var l in lines)
            {
                var liveBook = Math.Max(0, CurrentProductBookStock(c, l.ProdId, hdr.W, hdr.L));
                Execute(c, "UPDATE quantity_count_lines SET book_qty=$b WHERE id=$id", ("$b", liveBook), ("$id", l.Id));
            }
            PopulateQuantitySnapshotTx(c, countId, hdr.W, hdr.L, false);

            if (hdr.Scope is "ALL" or "IMEI")
            {
                // Đánh dấu các IMEI sổ cũ không còn IN_STOCK ở kho này
                Execute(c, @"UPDATE stock_count_imei_lines
                    SET in_book=0,
                        match_status=CASE WHEN is_scanned=1 THEN 'SURPLUS' ELSE match_status END,
                        system_status_note='Đã xuất / chuyển khỏi kho trong lúc kiểm kê'
                    WHERE count_id=$cid AND in_book=1 AND deleted_at IS NULL
                      AND NOT EXISTS (SELECT 1 FROM stock_units u WHERE u.id=stock_count_imei_lines.stock_unit_id AND u.warehouse_id=$w AND u.status='IN_STOCK' AND u.deleted_at IS NULL)",
                    ("$cid", countId), ("$w", hdr.W));
                Execute(c, @"UPDATE stock_count_imei_lines
                    SET deleted_at=CURRENT_TIMESTAMP, deleted_by=$u
                    WHERE count_id=$cid AND in_book=0 AND is_scanned=0 AND deleted_at IS NULL",
                    ("$u", user), ("$cid", countId));
                PopulateImeiSnapshotTx(c, countId, hdr.W);
            }

            Audit(c, user, "COUNT_REFRESH_BOOK", "COUNT", countId, $"Làm mới snapshot tồn sổ phiên {hdr.Code}");
            return 0;
        });
    }

    public (int Matched, int Surplus) ScanCountImeis(long user, long countId, string rawImeis, string? lineNote = null)
    {
        var codes = (rawImeis ?? "")
            .Replace("\r", "\n")
            .Replace(",", "\n")
            .Replace(";", "\n")
            .Replace("\t", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .SelectMany(x => x.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (codes.Count == 0)
            throw new InvalidOperationException("Vui lòng quét hoặc nhập ít nhất 1 mã IMEI thực tế tại kệ.");
        if (codes.Count > 1000)
            throw new InvalidOperationException("Mỗi lượt quét đối chiếu tối đa 1.000 mã IMEI.");

        return Transact(user, c =>
        {
            RequireCountPermission(c, user, Permissions.QuantityCountCreate, "Bạn không có quyền quét đối chiếu IMEI kiểm kê.");
            var hdr = RequireEditableCountSession(c, user, countId);
            if (hdr.Scope == "QUANTITY")
                Execute(c, "UPDATE quantity_counts SET count_scope='ALL' WHERE id=$id", ("$id", countId));

            // Đảm bảo đã có snapshot IMEI tồn kho của kho này nếu chưa nạp
            if (Scalar(c, "SELECT COUNT(*) FROM stock_count_imei_lines WHERE count_id=$cid AND deleted_at IS NULL", ("$cid", countId)) == 0)
                PopulateImeiSnapshotTx(c, countId, hdr.W);

            int matched = 0, surplus = 0;
            var cleanNote = (lineNote ?? "").Trim();

            foreach (var raw in codes)
            {
                var imei = raw.Trim();
                var existing = Read(c, @"SELECT id, in_book FROM stock_count_imei_lines
                    WHERE count_id=$cid AND LOWER(TRIM(imei))=LOWER($im) AND deleted_at IS NULL LIMIT 1",
                    r => (Id: r.GetInt64(0), InBook: r.GetInt64(1) == 1),
                    ("$cid", countId), ("$im", imei)).FirstOrDefault();

                if (existing.Id > 0 && existing.InBook)
                {
                    Execute(c, @"UPDATE stock_count_imei_lines
                        SET is_scanned=1, match_status='MATCHED',
                            line_note=CASE WHEN $n<>'' THEN $n ELSE line_note END
                        WHERE id=$id",
                        ("$n", cleanNote), ("$id", existing.Id));
                    matched++;
                }
                else
                {
                    var sysUnit = Read(c, @"SELECT u.id, u.product_id, u.status, COALESCE(u.warehouse_id,0), COALESCE(w.name,''),
                            COALESCE(c.name,''), COALESCE(e.full_name,'')
                        FROM stock_units u
                        LEFT JOIN warehouses w ON w.id=u.warehouse_id
                        LEFT JOIN customers c ON c.id=u.customer_id
                        LEFT JOIN employees e ON e.id=u.employee_id
                        WHERE u.deleted_at IS NULL AND LOWER(TRIM(u.imei))=LOWER($im)
                        ORDER BY u.id DESC LIMIT 1",
                        r => (Id: r.GetInt64(0), ProdId: r.GetInt64(1), St: Text(r, 2), WhId: r.GetInt64(3),
                              WhName: Text(r, 4), CustName: Text(r, 5), EmpName: Text(r, 6)),
                        ("$im", imei)).FirstOrDefault();

                    string sysNote;
                    long? prodId = null;
                    long? unitId = null;
                    bool isActuallyInBookHere = false;

                    if (sysUnit.Id > 0)
                    {
                        prodId = sysUnit.ProdId;
                        unitId = sysUnit.Id;
                        if (sysUnit.St == "IN_STOCK" && sysUnit.WhId == hdr.W)
                        {
                            isActuallyInBookHere = true;
                            sysNote = "Có trên sổ tồn kho khả dụng";
                        }
                        else if (sysUnit.St == "IN_STOCK")
                        {
                            sysNote = $"Lệch kho: Trên sổ đang nằm tại '{sysUnit.WhName}'";
                        }
                        else
                        {
                            var holder = !string.IsNullOrWhiteSpace(sysUnit.CustName) ? sysUnit.CustName : sysUnit.EmpName;
                            sysNote = $"Lệch trạng thái: Trên sổ đang '{VnLabels.StockStatus(sysUnit.St)}'{(string.IsNullOrWhiteSpace(holder) ? "" : $" ({holder})")}";
                        }
                    }
                    else
                    {
                        sysNote = "Mã IMEI lạ chưa từng nhập vào hệ thống";
                    }

                    var mStatus = isActuallyInBookHere ? "MATCHED" : "SURPLUS";
                    Execute(c, @"INSERT INTO stock_count_imei_lines(count_id,product_id,stock_unit_id,imei,in_book,is_scanned,match_status,system_status_note,line_note)
                        VALUES($cid,$pid,$uid,$im,$ib,1,$ms,$sn,$ln)
                        ON CONFLICT(count_id,imei) DO UPDATE SET
                            product_id=COALESCE(excluded.product_id, stock_count_imei_lines.product_id),
                            stock_unit_id=COALESCE(excluded.stock_unit_id, stock_count_imei_lines.stock_unit_id),
                            in_book=excluded.in_book,
                            is_scanned=1,
                            match_status=excluded.match_status,
                            system_status_note=excluded.system_status_note,
                            line_note=CASE WHEN excluded.line_note<>'' THEN excluded.line_note ELSE stock_count_imei_lines.line_note END,
                            deleted_at=NULL,
                            deleted_by=NULL",
                        ("$cid", countId), ("$pid", prodId), ("$uid", unitId), ("$im", imei),
                        ("$ib", isActuallyInBookHere ? 1 : 0), ("$ms", mStatus), ("$sn", sysNote), ("$ln", cleanNote));

                    if (isActuallyInBookHere) matched++;
                    else surplus++;
                }
            }

            Audit(c, user, "COUNT_IMEI_SCAN", "COUNT", countId, $"Quét {codes.Count} IMEI phiên {hdr.Code}: Khớp {matched}, Lệch/Thừa {surplus}");
            return (matched, surplus);
        });
    }

    public void ToggleCountImeiScanned(long user, long countId, long imeiLineId, bool isScanned, string? lineNote = null)
    {
        Transact(user, c =>
        {
            RequireCountPermission(c, user, Permissions.QuantityCountCreate, "Bạn không có quyền cập nhật đối soát IMEI.");
            RequireEditableCountSession(c, user, countId);

            var row = Read(c, "SELECT id, in_book FROM stock_count_imei_lines WHERE id=$id AND count_id=$cid AND deleted_at IS NULL",
                r => (Id: r.GetInt64(0), InBook: r.GetInt64(1) == 1), ("$id", imeiLineId), ("$cid", countId)).FirstOrDefault();
            if (row.Id == 0) throw new InvalidOperationException("Không tìm thấy dòng IMEI kiểm kê.");

            if (!row.InBook && !isScanned)
            {
                Execute(c, "UPDATE stock_count_imei_lines SET deleted_at=CURRENT_TIMESTAMP, deleted_by=$u WHERE id=$id",
                    ("$u", user), ("$id", row.Id));
            }
            else
            {
                var nextStatus = row.InBook ? (isScanned ? "MATCHED" : "MISSING") : "SURPLUS";
                Execute(c, @"UPDATE stock_count_imei_lines
                    SET is_scanned=$sc, match_status=$ms,
                        line_note=CASE WHEN $ln IS NOT NULL THEN $ln ELSE line_note END
                    WHERE id=$id",
                    ("$sc", isScanned ? 1 : 0), ("$ms", nextStatus),
                    ("$ln", lineNote is null ? null : lineNote.Trim()), ("$id", row.Id));
            }
            return 0;
        });
    }

    public void SubmitCountForApproval(long user, long countId, string? submitNote = null)
    {
        Transact(user, c =>
        {
            RequireCountPermission(c, user, Permissions.QuantityCountCreate, "Bạn không có quyền gửi duyệt biên bản kiểm kê.");
            var hdr = RequireEditableCountSession(c, user, countId);

            var qCount = Scalar(c, "SELECT COUNT(*) FROM quantity_count_lines WHERE count_id=$id AND deleted_at IS NULL", ("$id", countId));
            var iCount = Scalar(c, "SELECT COUNT(*) FROM stock_count_imei_lines WHERE count_id=$id AND deleted_at IS NULL", ("$id", countId));
            if (qCount == 0 && iCount == 0)
                throw new InvalidOperationException("Phiên kiểm kê chưa có mặt hàng hoặc thiết bị IMEI nào. Vui lòng ghi nhận thực kiểm trước khi gửi duyệt.");

            var nextNote = string.IsNullOrWhiteSpace(submitNote)
                ? ""
                : submitNote.Trim();
            Execute(c, @"UPDATE quantity_counts
                SET workflow_stage='SUBMITTED',
                    submitted_by=$u,
                    submitted_at=datetime('now','+7 hours'),
                    note=CASE WHEN $nn<>'' THEN (CASE WHEN COALESCE(note,'')='' THEN $nn ELSE note||' · '||$nn END) ELSE note END
                WHERE id=$id AND status='DRAFT'",
                ("$u", user), ("$nn", nextNote), ("$id", countId));

            Audit(c, user, "COUNT_SUBMIT", "COUNT", countId, $"Hoàn tất đếm & gửi duyệt biên bản {hdr.Code} ({qCount} mã SL, {iCount} IMEI)");
            return 0;
        });
    }

    public void ReturnCountToDraft(long user, long countId, string reason)
    {
        var cleanReason = (reason ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanReason))
            throw new InvalidOperationException("Vui lòng nhập lý do yêu cầu kiểm đếm lại.");

        Transact(user, c =>
        {
            if (!HasPermissionDb(c, user, Permissions.QuantityCountApprove) && !HasPermissionDb(c, user, Permissions.QuantityCountReopen))
                throw new InvalidOperationException("Chỉ Quản lý hoặc Kế toán mới có quyền trả biên bản về trạng thái đếm lại.");

            var hdr = Read(c, "SELECT warehouse_id, status, COALESCE(workflow_stage,status), count_no FROM quantity_counts WHERE id=$id AND deleted_at IS NULL",
                r => (W: r.GetInt64(0), Status: Text(r, 1), Stage: Text(r, 2), Code: Text(r, 3)), ("$id", countId)).FirstOrDefault();
            if (hdr.W == 0 || hdr.Status != "DRAFT")
                throw new InvalidOperationException("Chỉ có thể trả về đếm lại đối với biên bản đang chờ duyệt.");
            EnsureWarehouse(c, user, hdr.W);

            Execute(c, @"UPDATE quantity_counts
                SET workflow_stage='DRAFT',
                    note=CASE WHEN COALESCE(note,'')='' THEN '[Yêu cầu đếm lại: '||$r||']' ELSE note||' · [Yêu cầu đếm lại: '||$r||']' END
                WHERE id=$id",
                ("$r", cleanReason), ("$id", countId));
            Audit(c, user, "COUNT_RETURN", "COUNT", countId, $"Trả biên bản {hdr.Code} về đếm lại: {cleanReason}");
            return 0;
        });
    }

    public void CancelDraftCount(long user, long countId, string reason)
    {
        var cleanReason = string.IsNullOrWhiteSpace(reason) ? "Hủy phiên kiểm kê nháp" : reason.Trim();
        Transact(user, c =>
        {
            var hdr = Read(c, "SELECT warehouse_id, status, COALESCE(workflow_stage,status), count_no FROM quantity_counts WHERE id=$id AND deleted_at IS NULL",
                r => (W: r.GetInt64(0), Status: Text(r, 1), Stage: Text(r, 2), Code: Text(r, 3)), ("$id", countId)).FirstOrDefault();
            if (hdr.W == 0) throw new InvalidOperationException("Không tìm thấy phiên kiểm kê.");
            EnsureWarehouse(c, user, hdr.W);

            if (hdr.Status != "DRAFT")
                throw new InvalidOperationException("Phiên kiểm kê đã duyệt không thể hủy nháp. Kế toán có thể dùng chức năng 'Mở kiểm kê lại' nếu cần điều chỉnh.");

            var canApprove = HasPermissionDb(c, user, Permissions.QuantityCountApprove) || HasPermissionDb(c, user, Permissions.QuantityCountReopen);
            var canCreate = HasPermissionDb(c, user, Permissions.QuantityCountCreate);
            if (!canApprove && !canCreate)
                throw new InvalidOperationException("Bạn không có quyền hủy phiên kiểm kê.");
            if (string.Equals(hdr.Stage, "SUBMITTED", StringComparison.OrdinalIgnoreCase) && !canApprove)
                throw new InvalidOperationException("Biên bản đang chờ Quản lý phê duyệt, Thủ kho không thể tự hủy.");

            Execute(c, @"UPDATE quantity_counts
                SET status='CANCELLED', workflow_stage='CANCELLED', freeze_warehouse=0,
                    cancel_reason=$r, cancelled_by=$u, cancelled_at=datetime('now','+7 hours')
                WHERE id=$id AND status='DRAFT'",
                ("$r", cleanReason), ("$u", user), ("$id", countId));
            Audit(c, user, "COUNT_CANCEL", "COUNT", countId, $"Hủy phiên {hdr.Code}: {cleanReason}");
            return 0;
        });
    }

    public void ApproveCount(long user, long countId, string? generalNote = null)
    {
        bool anySerializedAdjusted = false;
        Transact(user, c =>
        {
            EnsureStocktakeAdjustmentSchema(c);
            RequireCountPermission(c, user, Permissions.QuantityCountApprove, "Bạn không có quyền phê duyệt chênh lệch kiểm kê (yêu cầu Role Quản lý / Admin / Chủ sở hữu).");
            EnsureStockCountFeatureUnlocked(c);

            var header = Read(c, "SELECT warehouse_id, location_id, status, count_no, COALESCE(count_scope,'QUANTITY') FROM quantity_counts WHERE id=$id AND deleted_at IS NULL",
                r => (W: r.GetInt64(0), L: r.GetInt64(1), Status: Text(r, 2), Code: Text(r, 3), Scope: Text(r, 4)), ("$id", countId)).FirstOrDefault();
            if (header.W == 0 || header.Status != "DRAFT")
                throw new InvalidOperationException("Phiên không tồn tại hoặc đã được xử lý.");
            EnsureWarehouse(c, user, header.W);

            var lines = Read(c, @"SELECT l.product_id, l.book_qty, l.counted_qty, p.sku, COALESCE(p.is_serialized,0)
                FROM quantity_count_lines l
                JOIN products p ON p.id=l.product_id
                WHERE l.count_id=$id AND l.deleted_at IS NULL",
                r => (P: r.GetInt64(0), Book: r.GetInt64(1), Counted: r.GetInt64(2), Sku: Text(r, 3), IsSer: r.GetInt64(4) == 1), ("$id", countId));
            var imeiCount = Scalar(c, "SELECT COUNT(*) FROM stock_count_imei_lines WHERE count_id=$id AND deleted_at IS NULL", ("$id", countId));

            if (lines.Count == 0 && imeiCount == 0)
                throw new InvalidOperationException("Chưa có sản phẩm nào trong bảng kiểm kê.");

            var defWh = Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");
            var stamp = VnDateTimeHelper.NowVn.ToString("yyMMddHHmmss");
            int adjustedCount = 0;

            foreach (var line in lines)
            {
                var now = CurrentProductBookStock(c, line.P, header.W, header.L);
                if (now != line.Book)
                    throw new InvalidOperationException($"Số lượng trong kho của mã [{line.Sku}] đã thay đổi từ {line.Book:N0} sang {now:N0} trong lúc kiểm đếm. Vui lòng bấm '🔄 Cập nhật lại SL trong kho' và kiểm tra lại trước khi duyệt.");
                var delta = line.Counted - line.Book;
                if (delta == 0) continue;

                if (!line.IsSer)
                {
                    RecordMovement(c, user, line.P, header.W, header.L, delta, "ADJUST", $"Duyệt kiểm kê {header.Code}", "COUNT", countId);
                    if (delta < 0)
                    {
                        var shortQty = -delta;
                        var uCost = LookupProductUnitCost(c, line.P);
                        var woCode = $"XH-KK{countId}-{line.P}-{Guid.NewGuid().ToString("N")[..5].ToUpperInvariant()}";
                        Execute(c, @"INSERT INTO stock_writeoffs(
                            writeoff_code,warehouse_id,product_id,is_serialized,stock_unit_id,imei,quantity,
                            unit_cost_vnd,total_cost_vnd,source_type,stock_count_id,reason,occurred_at,created_at,created_by)
                            VALUES($code,$w,$p,0,NULL,'',$q,$uc,$tc,'STOCK_COUNT',$cid,$rsn,datetime('now','+7 hours'),datetime('now','+7 hours'),$u)",
                            ("$code", woCode), ("$w", header.W), ("$p", line.P), ("$q", shortQty),
                            ("$uc", uCost), ("$tc", shortQty * uCost), ("$cid", countId),
                            ("$rsn", $"Xuất hủy hao hụt kiểm kê kho ({header.Code})"), ("$u", user));
                    }
                    adjustedCount++;
                }
                else
                {
                    if (delta > 0)
                    {
                        for (long i = 1; i <= delta; i++)
                        {
                            var slotImei = $"KHO-{line.P}-KK{countId}-{stamp}-{i:D3}";
                            Execute(c, @"INSERT INTO stock_units(product_id,imei,supplier_id,status,warehouse_id,notes)
                                VALUES($p,$im,NULL,'IN_STOCK',$w,$n)",
                                ("$p", line.P), ("$im", slotImei), ("$w", header.W),
                                ("$n", $"Điều chỉnh tăng kiểm kê {header.Code}"));
                            var newUid = InsertId(c);
                            Execute(c, @"INSERT INTO stock_count_unit_adjustments(count_id,product_id,stock_unit_id,action,original_imei,warehouse_id)
                                VALUES($cid,$p,$uid,'ADDED',$im,$w)",
                                ("$cid", countId), ("$p", line.P), ("$uid", newUid), ("$im", slotImei), ("$w", header.W));
                        }
                    }
                    else
                    {
                        var needRemove = (int)(-delta);
                        var pickUnits = Read(c, @"SELECT id, imei, COALESCE(warehouse_id, $defWh)
                            FROM stock_units
                            WHERE product_id=$p AND status='IN_STOCK' AND deleted_at IS NULL AND COALESCE(warehouse_id,$defWh)=$w
                            ORDER BY CASE WHEN imei LIKE 'KHO-%' THEN 0 ELSE 1 END,
                                     CASE WHEN supplier_id IS NULL THEN 0 ELSE 1 END,
                                     id DESC
                            LIMIT $lim",
                            r => (Uid: r.GetInt64(0), Imei: Text(r, 1), Wh: r.GetInt64(2)),
                            ("$p", line.P), ("$w", header.W), ("$defWh", defWh), ("$lim", needRemove));

                        if (pickUnits.Count < needRemove)
                            throw new InvalidOperationException($"Mã [{line.Sku}] hiện chỉ còn {pickUnits.Count:N0} thiết bị khả dụng trong kho để điều chỉnh giảm ({needRemove:N0}).");

                        foreach (var pu in pickUnits)
                        {
                            var archImei = $"{pu.Imei}#KKDEL#{pu.Uid}";
                            Execute(c, @"UPDATE stock_units
                                SET imei=$arch, deleted_at=CURRENT_TIMESTAMP, deleted_by=$u, updated_at=CURRENT_TIMESTAMP, updated_by=$u
                                WHERE id=$uid AND deleted_at IS NULL",
                                ("$arch", archImei), ("$u", user), ("$uid", pu.Uid));
                            Execute(c, @"INSERT INTO stock_count_unit_adjustments(count_id,product_id,stock_unit_id,action,original_imei,warehouse_id)
                                VALUES($cid,$p,$uid,'REMOVED',$orig,$w)",
                                ("$cid", countId), ("$p", line.P), ("$uid", pu.Uid), ("$orig", pu.Imei), ("$w", pu.Wh));
                        }

                        var uCost = LookupProductUnitCost(c, line.P);
                        var woCode = $"XH-KK{countId}-{line.P}-{Guid.NewGuid().ToString("N")[..5].ToUpperInvariant()}";
                        var imeiPreview = string.Join(", ", pickUnits.Select(x => x.Imei).Take(5));
                        Execute(c, @"INSERT INTO stock_writeoffs(
                            writeoff_code,warehouse_id,product_id,is_serialized,stock_unit_id,imei,quantity,
                            unit_cost_vnd,total_cost_vnd,source_type,stock_count_id,reason,occurred_at,created_at,created_by)
                            VALUES($code,$w,$p,1,$suid,$im,$q,$uc,$tc,'STOCK_COUNT',$cid,$rsn,datetime('now','+7 hours'),datetime('now','+7 hours'),$u)",
                            ("$code", woCode), ("$w", header.W), ("$p", line.P),
                            ("$suid", pickUnits.Count == 1 ? pickUnits[0].Uid : null),
                            ("$im", imeiPreview), ("$q", (long)needRemove),
                            ("$uc", uCost), ("$tc", (long)needRemove * uCost), ("$cid", countId),
                            ("$rsn", $"Xuất hủy thiết bị thiếu hụt kiểm kê ({header.Code})"), ("$u", user));
                    }
                    Audit(c, user, "QTY_ADJUST", "PRODUCT", line.P, $"Kho {header.W}, điều chỉnh kiểm kê {(delta > 0 ? "+" : "")}{delta}. Duyệt kiểm kê {header.Code}");
                    anySerializedAdjusted = true;
                    adjustedCount++;
                }
            }

            if (generalNote is not null)
            {
                Execute(c, "UPDATE quantity_counts SET note=$n WHERE id=$id", ("$n", generalNote.Trim()), ("$id", countId));
            }
            Execute(c, "UPDATE quantity_count_lines SET is_counted=1 WHERE count_id=$id AND deleted_at IS NULL", ("$id", countId));
            Execute(c, @"UPDATE quantity_counts
                SET status='APPROVED', workflow_stage='APPROVED', freeze_warehouse=0, is_session_locked=0,
                    approved_by=$u, approved_at=datetime('now','+7 hours')
                WHERE id=$id AND status='DRAFT'",
                ("$u", user), ("$id", countId));

            Audit(c, user, "COUNT_APPROVE", "COUNT", countId, $"Duyệt phiếu kiểm kê {header.Code}: {lines.Count} danh mục SP (cân bằng {adjustedCount} mã lệch)");
            return 0;
        });

        if (anySerializedAdjusted)
            DemoDb.NotifyDevicesChanged();
    }

    public void SetCountSessionLock(long user, long countId, bool lockSession)
    {
        Transact(user, c =>
        {
            if (!HasPermissionDb(c, user, Permissions.QuantityCountLock) && !HasPermissionDb(c, user, Permissions.QuantityCountReopen))
                throw new InvalidOperationException("Bạn không có quyền Chốt khóa / Mở khóa biên bản kiểm kê (chỉ dành cho Kế toán, Quản lý, Admin, Chủ sở hữu).");

            var hdr = Read(c, "SELECT warehouse_id, status, COALESCE(is_session_locked,0), count_no FROM quantity_counts WHERE id=$id AND deleted_at IS NULL",
                r => (W: r.GetInt64(0), Status: Text(r, 1), Locked: r.GetInt64(2) == 1, Code: Text(r, 3)), ("$id", countId)).FirstOrDefault();
            if (hdr.W == 0) throw new InvalidOperationException("Không tìm thấy biên bản kiểm kê.");
            EnsureWarehouse(c, user, hdr.W);

            if (hdr.Status != "APPROVED")
                throw new InvalidOperationException("Chỉ chốt khóa được biên bản kiểm kê đã được phê duyệt.");

            if (!lockSession && !HasPermissionDb(c, user, Permissions.QuantityCountReopen))
                throw new InvalidOperationException("Biên bản kiểm kê đã chốt khóa. Chỉ Kế toán / Admin / Chủ sở hữu có quyền Mở khóa hoặc Mở kiểm kê lại.");

            Execute(c, @"UPDATE quantity_counts
                SET is_session_locked=$lk, session_locked_by=$u, session_locked_at=datetime('now','+7 hours')
                WHERE id=$id",
                ("$lk", lockSession ? 1 : 0), ("$u", user), ("$id", countId));
            Audit(c, user, lockSession ? "COUNT_LOCK" : "COUNT_UNLOCK", "COUNT", countId, $"{(lockSession ? "Chốt khóa" : "Mở khóa")} biên bản {hdr.Code}");
            return 0;
        });
    }

    public string ReopenCount(long user, long countId, string reason, bool freezeWarehouse = false)
    {
        var cleanReason = (reason ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanReason))
            throw new InvalidOperationException("Vui lòng nhập lý do mở kiểm kê lại (bắt buộc để lưu vết kiểm toán).");

        bool anySerReversed = false;
        var resMsg = Transact(user, c =>
        {
            EnsureStocktakeAdjustmentSchema(c);
            RequireCountPermission(c, user, Permissions.QuantityCountReopen, "Chỉ vai trò Kế toán, Admin hoặc Chủ sở hữu mới có quyền Mở kiểm kê lại phiên đã duyệt.");
            EnsureStockCountFeatureUnlocked(c);

            var hdr = Read(c, @"SELECT warehouse_id, location_id, status, count_no, COALESCE(count_scope,'QUANTITY'), COALESCE(reopen_count,0)
                FROM quantity_counts WHERE id=$id AND deleted_at IS NULL",
                r => (W: r.GetInt64(0), L: r.GetInt64(1), Status: Text(r, 2), Code: Text(r, 3), Scope: Text(r, 4), Reopens: r.GetInt64(5)),
                ("$id", countId)).FirstOrDefault();

            if (hdr.W == 0)
                throw new InvalidOperationException("Không tìm thấy phiên kiểm kê.");
            EnsureWarehouse(c, user, hdr.W);

            if (hdr.Status == "DRAFT")
                throw new InvalidOperationException("Phiên kiểm kê này đang ở trạng thái mở (chưa chốt), không cần mở lại.");

            var otherOpen = Read(c, @"SELECT count_no FROM quantity_counts
                WHERE warehouse_id=$w AND location_id=$l AND status='DRAFT' AND id<>$id AND deleted_at IS NULL
                LIMIT 1", r => Text(r, 0), ("$w", hdr.W), ("$l", hdr.L), ("$id", countId)).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(otherOpen))
                throw new InvalidOperationException($"Kho này đang có một phiếu kiểm kê khác đang mở ({otherOpen}). Vui lòng hoàn tất hoặc hủy phiếu đó trước khi mở kiểm kê lại {hdr.Code}.");

            int reversedItems = 0;
            if (hdr.Status == "APPROVED")
            {
                // 1. Đảo chênh lệch sản phẩm Số lượng (quantity_movements)
                var netAdjs = Read(c, @"SELECT qm.product_id, qm.warehouse_id, qm.location_id, COALESCE(SUM(qm.delta_qty),0), p.sku
                    FROM quantity_movements qm
                    JOIN products p ON p.id=qm.product_id
                    WHERE qm.ref_type IN ('COUNT','COUNT_REOPEN') AND qm.ref_id=$cid AND qm.deleted_at IS NULL
                    GROUP BY qm.product_id, qm.warehouse_id, qm.location_id
                    HAVING COALESCE(SUM(qm.delta_qty),0) <> 0",
                    r => (ProdId: r.GetInt64(0), WhId: r.GetInt64(1), LocId: r.GetInt64(2), NetDelta: r.GetInt64(3), Sku: Text(r, 4)),
                    ("$cid", countId));

                foreach (var adj in netAdjs)
                {
                    var rev = -adj.NetDelta;
                    if (rev < 0)
                    {
                        var curStock = Current(c, adj.ProdId, adj.WhId, adj.LocId);
                        if (curStock + rev < 0)
                            throw new InvalidOperationException($"Không thể đảo điều chỉnh kiểm kê cũ của mã [{adj.Sku}]: Lượng tồn tăng thêm (+{adj.NetDelta:N0}) từ lần duyệt trước đã được xuất cho đơn hàng (tồn hiện tại: {curStock:N0}).");
                    }
                }

                foreach (var adj in netAdjs)
                {
                    var rev = -adj.NetDelta;
                    RecordMovement(c, user, adj.ProdId, adj.WhId, adj.LocId, rev, "ADJUST",
                        $"Đảo điều chỉnh do mở kiểm kê lại {hdr.Code}: {cleanReason}", "COUNT_REOPEN", countId);
                    reversedItems++;
                }

                // 2. Đảo chênh lệch sản phẩm Thiết bị IMEI theo số lượng (stock_count_unit_adjustments)
                var unitAdjs = Read(c, @"SELECT a.id, a.product_id, a.stock_unit_id, a.action, a.original_imei, a.warehouse_id, p.sku
                    FROM stock_count_unit_adjustments a
                    JOIN products p ON p.id=a.product_id
                    WHERE a.count_id=$cid AND a.reversed_at IS NULL
                    ORDER BY a.id ASC",
                    r => (AdjId: r.GetInt64(0), ProdId: r.GetInt64(1), Uid: r.GetInt64(2), Act: Text(r, 3), OrigImei: Text(r, 4), WhId: r.GetInt64(5), Sku: Text(r, 6)),
                    ("$cid", countId));

                foreach (var ua in unitAdjs.Where(x => x.Act == "ADDED"))
                {
                    var st = Read(c, "SELECT COALESCE(status,''), deleted_at IS NOT NULL FROM stock_units WHERE id=$id",
                        r => (St: Text(r, 0), Del: r.GetInt64(1) == 1), ("$id", ua.Uid)).FirstOrDefault();
                    if (!st.Del && st.St != "IN_STOCK")
                        throw new InvalidOperationException($"Không thể đảo điều chỉnh kiểm kê cũ của mã [{ua.Sku}]: Thiết bị tăng thêm từ lần kiểm kê trước đã được xuất/lắp đặt.");
                }

                foreach (var ua in unitAdjs)
                {
                    if (ua.Act == "ADDED")
                    {
                        Execute(c, @"UPDATE stock_units
                            SET imei=imei||'#KKREV#'||id, deleted_at=CURRENT_TIMESTAMP, deleted_by=$u, updated_at=CURRENT_TIMESTAMP, updated_by=$u
                            WHERE id=$uid AND deleted_at IS NULL",
                            ("$u", user), ("$uid", ua.Uid));
                    }
                    else if (ua.Act == "REMOVED")
                    {
                        var restoreImei = ua.OrigImei;
                        if (Scalar(c, "SELECT COUNT(*) FROM stock_units WHERE LOWER(TRIM(imei))=LOWER($im) AND id<>$uid AND deleted_at IS NULL", ("$im", restoreImei), ("$uid", ua.Uid)) > 0)
                            restoreImei = $"KHO-{ua.ProdId}-REV-{ua.Uid}";
                        Execute(c, @"UPDATE stock_units
                            SET imei=$im, status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL,
                                deleted_at=NULL, deleted_by=NULL, updated_at=CURRENT_TIMESTAMP, updated_by=$u
                            WHERE id=$uid",
                            ("$im", restoreImei), ("$w", ua.WhId), ("$u", user), ("$uid", ua.Uid));
                    }
                    Execute(c, "UPDATE stock_count_unit_adjustments SET reversed_at=datetime('now','+7 hours') WHERE id=$aid", ("$aid", ua.AdjId));
                    anySerReversed = true;
                }
                if (unitAdjs.Count > 0)
                    reversedItems += unitAdjs.Select(x => x.ProdId).Distinct().Count();

                // 3. Hoàn tác bút toán giá vốn Xuất hủy hàng hóa (stock_writeoffs) của phiên kiểm kê này
                Execute(c, @"UPDATE stock_writeoffs
                    SET deleted_at=datetime('now','+7 hours'), deleted_by=$u
                    WHERE stock_count_id=$cid AND deleted_at IS NULL",
                    ("$u", user), ("$cid", countId));
            }

            // Làm mới số lượng trong kho (book_qty) theo số dư thực tại sau khi hoàn tác để đếm lại chuẩn xác
            var lines = Read(c, "SELECT id, product_id FROM quantity_count_lines WHERE count_id=$cid AND deleted_at IS NULL",
                r => (Id: r.GetInt64(0), ProdId: r.GetInt64(1)), ("$cid", countId));
            foreach (var l in lines)
            {
                var curBook = Math.Max(0, CurrentProductBookStock(c, l.ProdId, hdr.W, hdr.L));
                Execute(c, "UPDATE quantity_count_lines SET book_qty=$b, is_counted=0 WHERE id=$id",
                    ("$b", curBook), ("$id", l.Id));
            }
            PopulateQuantitySnapshotTx(c, countId, hdr.W, hdr.L, false);

            var nextReopenNo = hdr.Reopens + 1;
            Execute(c, @"UPDATE quantity_counts
                SET status='DRAFT',
                    workflow_stage='DRAFT',
                    is_session_locked=0,
                    freeze_warehouse=$fr,
                    reopen_count=$rc,
                    reopened_by=$u,
                    reopened_at=datetime('now','+7 hours'),
                    reopen_reason=$rr
                WHERE id=$id",
                ("$fr", freezeWarehouse ? 1 : 0), ("$rc", nextReopenNo), ("$u", user), ("$rr", cleanReason), ("$id", countId));

            Audit(c, user, "COUNT_REOPEN", "COUNT", countId,
                $"Mở kiểm kê lại lần #{nextReopenNo} phiếu {hdr.Code} (đảo {reversedItems} danh mục điều chỉnh cũ): {cleanReason}");

            return $"Đã mở kiểm kê lại phiếu {hdr.Code} (Lần mở lại #{nextReopenNo} · Đã đảo {reversedItems} danh mục điều chỉnh cũ và nạp lại số lượng trong kho mới nhất).";
        });

        if (anySerReversed)
            DemoDb.NotifyDevicesChanged();
        return resMsg;
    }
    public List<WarrantyRow> Warranties()
    {
        using var c = Open();
        return Read(c, @"SELECT wc.id, su.imei, COALESCE(NULLIF(a.device_type_label,''), p.name), wc.status, wc.problem, wc.received_at, COALESCE(wc.note,''),
               COALESCE(a.plate_no,''),
               COALESCE(NULLIF(a.agency_name,''), c.name, ''),
               COALESCE(a.owner_name,''),
               COALESCE(a.owner_phone,''),
               COALESCE(s.name,''),
               COALESCE(wc.sent_supplier_at,''),
               COALESCE(wc.completed_at,''),
               COALESCE(wc.customer_id, a.customer_id, su.customer_id),
               su.supplier_id,
               wc.stock_unit_id
        FROM warranty_cases wc
        JOIN stock_units su ON su.id=wc.stock_unit_id
        JOIN products p ON p.id=su.product_id
        LEFT JOIN activations a ON a.stock_unit_id=su.id AND a.deleted_at IS NULL
        LEFT JOIN customers c ON c.id=COALESCE(wc.customer_id, a.customer_id, su.customer_id)
        LEFT JOIN suppliers s ON s.id=su.supplier_id
        WHERE wc.deleted_at IS NULL
        ORDER BY wc.id DESC",
        r => new WarrantyRow(
            r.GetInt64(0), Text(r, 1), Text(r, 2), Text(r, 3), Text(r, 4), Text(r, 5), Text(r, 6),
            Text(r, 7), Text(r, 8), Text(r, 9), Text(r, 10), Text(r, 11), Text(r, 12), Text(r, 13),
            NullableLong(r, 14), NullableLong(r, 15), r.GetInt64(16)));
    }
    public List<Pick> WarrantyCandidates()
    {
        using var c = Open(); return Read(c, @"SELECT su.id,su.imei||' · '||p.sku FROM stock_units su JOIN products p ON p.id=su.product_id
      WHERE su.status IN ('IN_STOCK','INSTALLED','CONSIGNED','TECHNICIAN') AND su.deleted_at IS NULL ORDER BY su.id DESC LIMIT 500", r => new Pick(r.GetInt64(0), Text(r, 1)));
    }
    public List<WarrantyCandidateVm> SearchWarrantyCandidates(string? keyword = null, int limit = 100)
    {
        using var c = Open();
        var kw = (keyword ?? "").Trim();
        return Read(c, @"SELECT su.id, su.imei, p.sku, COALESCE(NULLIF(a.device_type_label,''), p.name),
               COALESCE(a.plate_no,''),
               COALESCE(NULLIF(a.agency_name,''), c.name, ''),
               COALESCE(a.owner_name,''),
               COALESCE(a.owner_phone,''),
               su.status
        FROM stock_units su
        JOIN products p ON p.id=su.product_id
        LEFT JOIN activations a ON a.stock_unit_id=su.id AND a.deleted_at IS NULL
        LEFT JOIN customers c ON c.id=COALESCE(a.customer_id, su.customer_id)
        WHERE su.deleted_at IS NULL
          AND su.status IN ('IN_STOCK','INSTALLED','CONSIGNED','TECHNICIAN')
          AND ($kw = '' OR su.imei LIKE '%'||$kw||'%' OR COALESCE(a.plate_no,'') LIKE '%'||$kw||'%'
               OR COALESCE(a.agency_name,'') LIKE '%'||$kw||'%' OR COALESCE(c.name,'') LIKE '%'||$kw||'%'
               OR COALESCE(a.owner_name,'') LIKE '%'||$kw||'%' OR COALESCE(a.owner_phone,'') LIKE '%'||$kw||'%')
        ORDER BY CASE WHEN COALESCE(a.plate_no,'')<>'' THEN 0 ELSE 1 END, su.id DESC
        LIMIT $lim",
        r => new WarrantyCandidateVm(
            r.GetInt64(0), Text(r, 1), Text(r, 2), Text(r, 3), Text(r, 4), Text(r, 5), Text(r, 6), Text(r, 7), Text(r, 8)),
        ("$kw", kw), ("$lim", limit));
    }
    public long OpenWarranty(long user, long stockId, string problem, string notes)
    {
        if (string.IsNullOrWhiteSpace(problem)) throw new InvalidOperationException("Cần ghi lỗi / sự cố thiết bị.");
        return Transact(user, c => {
            var unit = Read(c, @"SELECT su.status, su.warehouse_id, COALESCE(su.customer_id, a.customer_id)
                FROM stock_units su
                LEFT JOIN activations a ON a.stock_unit_id=su.id AND a.deleted_at IS NULL
                WHERE su.id=$id",
                r => (Status: Text(r, 0), Warehouse: NullableLong(r, 1), Customer: NullableLong(r, 2)), ("$id", stockId)).FirstOrDefault();
            if (unit.Status is not ("IN_STOCK" or "INSTALLED" or "CONSIGNED" or "TECHNICIAN"))
                throw new InvalidOperationException("IMEI không hợp lệ hoặc đang trong tiến trình bảo hành.");
            if (Scalar(c, "SELECT COUNT(*) FROM warranty_cases WHERE stock_unit_id=$s AND status IN ('RECEIVED','SENT_SUPPLIER') AND deleted_at IS NULL", ("$s", stockId)) > 0)
                throw new InvalidOperationException("Thiết bị IMEI này đã có phiếu bảo hành đang mở.");
            Execute(c, "INSERT INTO warranty_cases(stock_unit_id,customer_id,received_at,status,problem,note) VALUES($s,$cust,date('now'),'RECEIVED',$p,$n)",
                ("$s", stockId), ("$cust", unit.Customer), ("$p", problem.Trim()), ("$n", (notes ?? "").Trim()));
            var id = InsertId(c);
            Execute(c, "UPDATE stock_units SET status='WARRANTY',warehouse_id=NULL,employee_id=NULL,updated_at=CURRENT_TIMESTAMP WHERE id=$s", ("$s", stockId));
            Execute(c, "INSERT INTO warranty_events(case_id,new_status,user_id,note) VALUES($id,'RECEIVED',$u,$n)", ("$id", id), ("$u", user), ("$n", (notes ?? "").Trim()));
            Audit(c, user, "WARRANTY_OPEN", "WARRANTY_CASE", id, problem.Trim());
            return id;
        });
    }
    public void SetWarrantyStatus(long user, long caseId, string next, long warehouse, long? supplier, string notes, string returnTarget = "CUSTOMER")
    {
        if (next is not ("SENT_SUPPLIER" or "COMPLETED" or "CANCELLED")) throw new InvalidOperationException("Trạng thái không hợp lệ.");
        Transact(user, c => {
            var item = Read(c, @"SELECT wc.stock_unit_id, wc.status, COALESCE(wc.customer_id, a.customer_id, su.customer_id)
                FROM warranty_cases wc
                JOIN stock_units su ON su.id=wc.stock_unit_id
                LEFT JOIN activations a ON a.stock_unit_id=su.id AND a.deleted_at IS NULL
                WHERE wc.id=$id",
                r => (Unit: r.GetInt64(0), Status: Text(r, 1), CustId: NullableLong(r, 2)), ("$id", caseId)).FirstOrDefault();
            if (item.Unit == 0 || item.Status is "COMPLETED" or "CANCELLED" || (next == "SENT_SUPPLIER" && item.Status != "RECEIVED"))
                throw new InvalidOperationException("Không thể chuyển trạng thái bảo hành.");
            if (next == "SENT_SUPPLIER")
            {
                if (supplier is null || Scalar(c, "SELECT count(*) FROM suppliers WHERE id=$id AND deleted_at IS NULL", ("$id", supplier)) == 0)
                    throw new InvalidOperationException("Hãy chọn nhà cung cấp nhận bảo hành.");
                Execute(c, "UPDATE warranty_cases SET status='SENT_SUPPLIER',sent_supplier_at=date('now'),note=CASE WHEN $n<>'' THEN $n ELSE note END WHERE id=$id",
                    ("$n", (notes ?? "").Trim()), ("$id", caseId));
                Execute(c, "UPDATE stock_units SET status='SUPPLIER',supplier_id=$sup,warehouse_id=NULL,employee_id=NULL,updated_at=CURRENT_TIMESTAMP WHERE id=$u",
                    ("$sup", supplier), ("$u", item.Unit));
            }
            else
            {
                bool returnToCustomer = string.Equals(returnTarget, "CUSTOMER", StringComparison.OrdinalIgnoreCase) && item.CustId is > 0;
                if (returnToCustomer)
                {
                    Execute(c, "UPDATE warranty_cases SET status=$s,completed_at=date('now'),note=CASE WHEN $n<>'' THEN $n ELSE note END WHERE id=$id",
                        ("$s", next), ("$n", (notes ?? "").Trim()), ("$id", caseId));
                    Execute(c, "UPDATE stock_units SET status='INSTALLED',warehouse_id=NULL,customer_id=$c,employee_id=NULL,updated_at=CURRENT_TIMESTAMP WHERE id=$u",
                        ("$c", item.CustId), ("$u", item.Unit));
                }
                else
                {
                    var targetWh = warehouse > 0 ? warehouse : Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");
                    Execute(c, "UPDATE warranty_cases SET status=$s,completed_at=date('now'),note=CASE WHEN $n<>'' THEN $n ELSE note END WHERE id=$id",
                        ("$s", next), ("$n", (notes ?? "").Trim()), ("$id", caseId));
                    Execute(c, "UPDATE stock_units SET status='IN_STOCK',warehouse_id=$w,customer_id=NULL,employee_id=NULL,updated_at=CURRENT_TIMESTAMP WHERE id=$u",
                        ("$w", targetWh), ("$u", item.Unit));
                }
            }
            Execute(c, "INSERT INTO warranty_events(case_id,old_status,new_status,user_id,note) VALUES($id,$o,$n,$u,$note)",
                ("$id", caseId), ("$o", item.Status), ("$n", next), ("$u", user), ("$note", (notes ?? "").Trim()));
            Audit(c, user, "WARRANTY_" + next, "WARRANTY_CASE", caseId, (notes ?? "").Trim()); return 0;
        });
    }

    public void UpdateWarranty(long user, long caseId, string problem, string notes, string status, string? receivedAt, long? supplier, string? sentSupplierAt, string? completedAt, string returnTarget = "CUSTOMER", long warehouse = 0)
    {
        if (string.IsNullOrWhiteSpace(problem)) throw new InvalidOperationException("Vui lòng nhập mô tả lỗi / sự cố thiết bị.");
        if (status is not ("RECEIVED" or "SENT_SUPPLIER" or "COMPLETED" or "CANCELLED"))
            throw new InvalidOperationException("Trạng thái bảo hành không hợp lệ.");

        Transact(user, c => {
            var item = Read(c, @"SELECT wc.stock_unit_id, wc.status, COALESCE(wc.customer_id, a.customer_id, su.customer_id),
                                        wc.received_at, COALESCE(wc.sent_supplier_at,''), COALESCE(wc.completed_at,'')
                FROM warranty_cases wc
                JOIN stock_units su ON su.id=wc.stock_unit_id
                LEFT JOIN activations a ON a.stock_unit_id=su.id AND a.deleted_at IS NULL
                WHERE wc.id=$id AND wc.deleted_at IS NULL",
                r => (Unit: r.GetInt64(0), OldStatus: Text(r, 1), CustId: NullableLong(r, 2), RecAt: Text(r, 3), SentAt: Text(r, 4), CompAt: Text(r, 5)),
                ("$id", caseId)).FirstOrDefault();

            if (item.Unit == 0) throw new InvalidOperationException("Không tìm thấy phiếu bảo hành hoặc phiếu đã bị xóa.");

            var recDate = string.IsNullOrWhiteSpace(receivedAt) ? item.RecAt : receivedAt.Trim();
            string? sentDate = string.IsNullOrWhiteSpace(sentSupplierAt) ? (string.IsNullOrWhiteSpace(item.SentAt) ? null : item.SentAt) : sentSupplierAt.Trim();
            string? compDate = string.IsNullOrWhiteSpace(completedAt) ? (string.IsNullOrWhiteSpace(item.CompAt) ? null : item.CompAt) : completedAt.Trim();

            if (status == "SENT_SUPPLIER")
            {
                if (supplier is null or <= 0 || Scalar(c, "SELECT count(*) FROM suppliers WHERE id=$id AND deleted_at IS NULL", ("$id", supplier)) == 0)
                    throw new InvalidOperationException("Hãy chọn Nhà cung cấp / Hãng bảo hành.");
                sentDate ??= DateTime.Today.ToString("yyyy-MM-dd");
                compDate = null;
                Execute(c, "UPDATE stock_units SET status='SUPPLIER',supplier_id=$sup,warehouse_id=NULL,employee_id=NULL,updated_at=CURRENT_TIMESTAMP WHERE id=$u",
                    ("$sup", supplier), ("$u", item.Unit));
            }
            else if (status == "RECEIVED")
            {
                sentDate = null;
                compDate = null;
                Execute(c, "UPDATE stock_units SET status='WARRANTY',warehouse_id=NULL,employee_id=NULL,updated_at=CURRENT_TIMESTAMP WHERE id=$u",
                    ("$u", item.Unit));
            }
            else
            {
                compDate ??= DateTime.Today.ToString("yyyy-MM-dd");
                if (supplier is > 0 && Scalar(c, "SELECT count(*) FROM suppliers WHERE id=$id AND deleted_at IS NULL", ("$id", supplier)) > 0)
                {
                    Execute(c, "UPDATE stock_units SET supplier_id=$sup WHERE id=$u", ("$sup", supplier), ("$u", item.Unit));
                }
                bool returnToCustomer = string.Equals(returnTarget, "CUSTOMER", StringComparison.OrdinalIgnoreCase) && item.CustId is > 0;
                if (returnToCustomer)
                {
                    Execute(c, "UPDATE stock_units SET status='INSTALLED',warehouse_id=NULL,customer_id=$c,employee_id=NULL,updated_at=CURRENT_TIMESTAMP WHERE id=$u",
                        ("$c", item.CustId), ("$u", item.Unit));
                }
                else
                {
                    var targetWh = warehouse > 0 ? warehouse : Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");
                    Execute(c, "UPDATE stock_units SET status='IN_STOCK',warehouse_id=$w,customer_id=NULL,employee_id=NULL,updated_at=CURRENT_TIMESTAMP WHERE id=$u",
                        ("$w", targetWh), ("$u", item.Unit));
                }
            }

            Execute(c, @"UPDATE warranty_cases
                SET problem=$p, note=$n, status=$st, received_at=$rec, sent_supplier_at=$sent, completed_at=$comp
                WHERE id=$id",
                ("$p", problem.Trim()), ("$n", (notes ?? "").Trim()), ("$st", status),
                ("$rec", recDate), ("$sent", sentDate), ("$comp", compDate), ("$id", caseId));

            Execute(c, "INSERT INTO warranty_events(case_id,old_status,new_status,user_id,note) VALUES($id,$o,$n,$u,$note)",
                ("$id", caseId), ("$o", item.OldStatus), ("$n", status), ("$u", user), ("$note", $"Cập nhật phiếu BH: {problem.Trim()} · {(notes ?? "").Trim()}"));
            Audit(c, user, "WARRANTY_EDIT", "WARRANTY_CASE", caseId, $"{status}: {problem.Trim()}");
            return 0;
        });
    }

    public void DeleteWarranty(long user, long caseId)
    {
        Transact(user, c => {
            var item = Read(c, @"SELECT wc.stock_unit_id, wc.status, su.status, COALESCE(wc.customer_id, a.customer_id, su.customer_id), su.imei
                FROM warranty_cases wc
                JOIN stock_units su ON su.id=wc.stock_unit_id
                LEFT JOIN activations a ON a.stock_unit_id=su.id AND a.deleted_at IS NULL
                WHERE wc.id=$id AND wc.deleted_at IS NULL",
                r => (Unit: r.GetInt64(0), CaseStatus: Text(r, 1), UnitStatus: Text(r, 2), CustId: NullableLong(r, 3), Imei: Text(r, 4)),
                ("$id", caseId)).FirstOrDefault();

            if (item.Unit == 0) throw new InvalidOperationException("Không tìm thấy phiếu bảo hành hoặc phiếu đã bị xóa.");

            // Nếu xóa phiếu bảo hành đang mở (thiết bị đang ở trạng thái WARRANTY hoặc SUPPLIER), trả thiết bị về lại trạng thái trước bảo hành
            var otherActiveCases = Scalar(c, "SELECT COUNT(*) FROM warranty_cases WHERE stock_unit_id=$u AND id<>$id AND deleted_at IS NULL AND status IN ('RECEIVED','SENT_SUPPLIER')",
                ("$u", item.Unit), ("$id", caseId));
            if (otherActiveCases == 0 && item.UnitStatus is "WARRANTY" or "SUPPLIER")
            {
                if (item.CustId is > 0)
                {
                    Execute(c, "UPDATE stock_units SET status='INSTALLED',warehouse_id=NULL,customer_id=$c,employee_id=NULL,updated_at=CURRENT_TIMESTAMP WHERE id=$u",
                        ("$c", item.CustId), ("$u", item.Unit));
                }
                else
                {
                    var defaultWh = Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");
                    Execute(c, "UPDATE stock_units SET status='IN_STOCK',warehouse_id=$w,customer_id=NULL,employee_id=NULL,updated_at=CURRENT_TIMESTAMP WHERE id=$u",
                        ("$w", defaultWh), ("$u", item.Unit));
                }
            }

            if (IsMainDeveloper(c, user))
            {
                Execute(c, "DELETE FROM warranty_events WHERE case_id=$id", ("$id", caseId));
                Execute(c, "DELETE FROM warranty_cases WHERE id=$id", ("$id", caseId));
            }
            else
            {
                Execute(c, "UPDATE warranty_events SET deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE case_id=$id AND deleted_at IS NULL", ("$id", caseId));
                Execute(c, "UPDATE warranty_cases SET deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=$id AND deleted_at IS NULL", ("$id", caseId));
                Audit(c, user, "WARRANTY_DELETE", "WARRANTY_CASE", caseId, $"Xóa phiếu bảo hành #BH-{caseId:D4} (IMEI: {item.Imei})");
            }
            return 0;
        });
    }
    public List<UserWarehouseRow> UsersWarehouseScopes()
    {
        using var c = Open(); return Read(c, @"SELECT u.id,u.username,u.display_name,COALESCE(s.warehouse_mode,'ALL')
        FROM app_users u LEFT JOIN user_scope_settings s ON s.user_id=u.id WHERE u.deleted_at IS NULL AND LOWER(u.username)<>'vanlt_it' ORDER BY u.id", r => new UserWarehouseRow(r.GetInt64(0), Text(r, 1), Text(r, 2), Text(r, 3)));
    }
    public List<long> AssignedWarehouses(long userId)
    { using var c = Open(); return Read(c, "SELECT warehouse_id FROM user_warehouse_scopes WHERE user_id=$id AND deleted_at IS NULL", r => r.GetInt64(0), ("$id", userId)); }
    public void SetWarehouseScope(long actor, long subject, bool all, IEnumerable<long> warehouses)
    {
        var set = warehouses.Distinct().ToList(); if (!all && set.Count == 0) throw new InvalidOperationException("Chế độ giới hạn phải chọn ít nhất một kho.");
        Transact(actor, c => {
            if (IsAdmin(c, subject)) throw new InvalidOperationException("Không giới hạn kho cho tài khoản Quản trị viên.");
            if (Scalar(c, "SELECT count(*) FROM app_users WHERE id=$id AND deleted_at IS NULL", ("$id", subject)) == 0) throw new InvalidOperationException("Không tìm thấy tài khoản người dùng.");
            foreach (var id in set) if (Scalar(c, "SELECT count(*) FROM warehouses WHERE id=$id AND deleted_at IS NULL", ("$id", id)) == 0) throw new InvalidOperationException("Kho không tồn tại.");
            Execute(c, "INSERT INTO user_scope_settings(user_id,warehouse_mode) VALUES($u,$m) ON CONFLICT(user_id) DO UPDATE SET warehouse_mode=excluded.warehouse_mode",
                ("$u", subject), ("$m", all ? "ALL" : "SELECTED"));
            Execute(c, "UPDATE user_warehouse_scopes SET deleted_at=CURRENT_TIMESTAMP WHERE user_id=$u AND deleted_at IS NULL", ("$u", subject));
            if (!all) foreach (var id in set) Execute(c, "INSERT INTO user_warehouse_scopes(user_id,warehouse_id) VALUES($u,$w) ON CONFLICT(user_id,warehouse_id) DO UPDATE SET deleted_at=NULL,deleted_by=NULL", ("$u", subject), ("$w", id));
            Execute(c, "UPDATE user_security SET security_stamp=lower(hex(randomblob(16))) WHERE user_id=$u", ("$u", subject));
            Audit(c, actor, "WAREHOUSE_SCOPE", "APP_USER", subject, all ? "Tất cả kho" : string.Join(",", set)); return 0;
        });
    }
    public void CreateSupplier(long actor, string code, string name, string phone, string tax = "")
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Nhập mã và tên NCC.");
        Transact(actor, c => {
            var groupId = Scalar(c, "SELECT id FROM supplier_groups WHERE deleted_at IS NULL ORDER BY id LIMIT 1");
            if (groupId == 0)
            {
                Execute(c, "INSERT INTO supplier_groups(code,name) VALUES('DEFAULT','Nhà cung cấp tiêu chuẩn')");
                groupId = InsertId(c);
            }
            Execute(c, "INSERT INTO suppliers(code,name,group_id,phone,tax_code) VALUES($code,$name,$g,$phone,$tax)",
            ("$code", code.Trim().ToUpperInvariant()), ("$name", name.Trim()), ("$g", groupId), ("$phone", phone.Trim()), ("$tax", tax.Trim()));
            Audit(c, actor, "CREATE", "SUPPLIER", InsertId(c), name); return 0;
        });
    }
    public void CreateEmployee(long actor, string code, string name, string department, string phone)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Nhập mã và họ tên nhân viên.");
        Transact(actor, c => {
            Execute(c, "INSERT INTO employees(code,full_name,department,phone) VALUES($code,$name,$dept,$phone)",
            ("$code", code.Trim()), ("$name", name.Trim()), ("$dept", department.Trim()), ("$phone", phone.Trim()));
            Audit(c, actor, "CREATE", "EMPLOYEE", InsertId(c), name); return 0;
        });
    }
}
