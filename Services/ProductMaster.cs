using Microsoft.Data.Sqlite;

namespace TNM.Management.Services;

/// <summary>
/// V7 canonical product master. PO/SO/IMEI and group price lists reference products.id.
/// </summary>
public sealed class ProductMaster(IWebHostEnvironment environment)
{
    public sealed record ProductRow(long Id, string Sku, string Name, long GroupId, string GroupName,
        string Kind, string Unit, bool UsesImei, int WarrantyMonths, bool IsActive, long StockInHand = 0,
        long StandardPriceVnd = 0, long RenewalPriceVnd = 0, string Notes = "");
    public sealed record GroupRow(long Id, string Code, string Name);
    public sealed record ProductDraft(long? Id, long GroupId, string Name, string Kind, string Unit, bool UsesImei, int WarrantyMonths, string? CustomSku = null,
        long StandardPriceVnd = 0, long RenewalPriceVnd = 0);
    private readonly string path = Path.Combine(environment.ContentRootPath, "App_Data", "tnm-local.db");

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, ForeignKeys = true, Pooling = true, DefaultTimeout = 15
        }.ToString());
        connection.Open(); AuditRuntime.Attach(connection);
        using var pragma = connection.CreateCommand(); pragma.CommandText = "PRAGMA busy_timeout=15000;"; pragma.ExecuteNonQuery();
        return connection;
    }
    private static SqliteCommand Sql(SqliteConnection c, string text, params (string Key, object? Value)[] p)
    {
        var cmd = c.CreateCommand(); cmd.CommandText = text;
        foreach (var (key, val) in p) cmd.Parameters.AddWithValue(key, val ?? DBNull.Value);
        return cmd;
    }
    private static void Execute(SqliteConnection c, string text, params (string Key, object? Value)[] p)
    { using var q = Sql(c, text, p); q.ExecuteNonQuery(); }
    private static long Count(SqliteConnection c, string text, params (string Key, object? Value)[] p)
    { using var q = Sql(c, text, p); return Convert.ToInt64(q.ExecuteScalar() ?? 0L); }
    private T Write<T>(long actor, Func<SqliteConnection, T> operation)
    { using var scope = AuditRuntime.As(actor); return Write(operation); }
    private T Write<T>(Func<SqliteConnection, T> operation)
    {
        using var c = Open(); Execute(c, "BEGIN IMMEDIATE;");
        try { var result = operation(c); Execute(c, "COMMIT;"); return result; }
        catch { Execute(c, "ROLLBACK;"); throw; }
    }

    public void Initialize()
    {
        using var c = Open();
        var hasStd = false;
        var hasNotes = false;
        using (var q = Sql(c, "PRAGMA table_info(products)"))
        using (var r = q.ExecuteReader())
        {
            while (r.Read())
            {
                var col = r.GetString(1);
                if (string.Equals(col, "standard_price_vnd", StringComparison.OrdinalIgnoreCase))
                    hasStd = true;
                else if (string.Equals(col, "notes", StringComparison.OrdinalIgnoreCase))
                    hasNotes = true;
            }
        }
        if (!hasStd)
            Execute(c, "ALTER TABLE products ADD COLUMN standard_price_vnd INTEGER NOT NULL DEFAULT 0");
        if (!hasNotes)
            Execute(c, "ALTER TABLE products ADD COLUMN notes TEXT NOT NULL DEFAULT ''");

        var hasProdDel = HasCol(c, "products", "deleted_at");
        var cam035Id = Count(c, $"SELECT COALESCE((SELECT id FROM products WHERE UPPER(TRIM(sku))='CAM035' {(hasProdDel ? "AND deleted_at IS NULL" : "")} AND COALESCE(is_serialized,0)=0 LIMIT 1), 0)");
        if (cam035Id > 0)
        {
            Execute(c, "BEGIN IMMEDIATE;");
            try
            {
                ConvertQuantityProductToSerialized(c, cam035Id, null);
                Execute(c, "COMMIT;");
                DemoDb.NotifyDevicesChanged();
            }
            catch
            {
                Execute(c, "ROLLBACK;");
                throw;
            }
        }
    }

    public List<GroupRow> Groups()
    {
        using var c = Open(); using var q = Sql(c, "SELECT id,code,name FROM product_groups WHERE deleted_at IS NULL ORDER BY name");
        using var r = q.ExecuteReader(); var rows = new List<GroupRow>();
        while (r.Read()) rows.Add(new GroupRow(r.GetInt64(0), r.GetString(1), r.GetString(2)));
        return rows;
    }

    public List<ProductRow> Products(bool includeInactive = false)
    {
        using var c = Open();
        var hasStd = false;
        var hasNotes = false;
        using (var ti = Sql(c, "PRAGMA table_info(products)"))
        using (var tr = ti.ExecuteReader())
        {
            while (tr.Read())
            {
                var col = tr.GetString(1);
                if (string.Equals(col, "standard_price_vnd", StringComparison.OrdinalIgnoreCase))
                    hasStd = true;
                else if (string.Equals(col, "notes", StringComparison.OrdinalIgnoreCase))
                    hasNotes = true;
            }
        }
        var stdExpr = hasStd ? "COALESCE(p.standard_price_vnd,0)" : "0";
        var notesExpr = hasNotes ? "COALESCE(p.notes,'')" : "''";
        using var q = Sql(c, $"""
            SELECT m.id,m.sku,m.name,m.group_id,m.group_name,m.product_kind,m.unit,m.is_serialized,m.warranty_months,m.is_active,
                   CASE
                     WHEN m.product_kind <> 'GOODS' THEN 0
                     WHEN m.is_serialized = 1 THEN
                       (SELECT COUNT(*) FROM stock_units u WHERE u.product_id=m.id AND u.status='IN_STOCK' AND u.deleted_at IS NULL)
                       + COALESCE((SELECT SUM(qm.delta_qty) FROM quantity_movements qm WHERE qm.product_id=m.id AND qm.deleted_at IS NULL), 0)
                     ELSE
                       COALESCE((SELECT SUM(qm.delta_qty) FROM quantity_movements qm WHERE qm.product_id=m.id AND qm.deleted_at IS NULL), 0)
                   END AS stock_in_hand,
                   {stdExpr},
                   COALESCE(p.renewal_fee_vnd,0),
                   {notesExpr}
            FROM v7_product_master m
            JOIN products p ON p.id=m.id
            WHERE ($all=1 OR m.is_active=1)
            ORDER BY m.id DESC;
            """, ("$all", includeInactive ? 1 : 0));
        using var r = q.ExecuteReader(); var rows = new List<ProductRow>();
        while (r.Read()) rows.Add(new ProductRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3),
            r.GetString(4), r.GetString(5), r.GetString(6), r.GetInt64(7) == 1, (int)r.GetInt64(8), r.GetInt64(9) == 1, r.GetInt64(10),
            r.GetInt64(11), r.GetInt64(12), r.GetString(13)));
        return rows;
    }

    private static void Validate(ProductDraft d)
    {
        if (d.GroupId <= 0 || string.IsNullOrWhiteSpace(d.Name) || d.Name.Trim().Length > 180 ||
           d.Kind is not ("GOODS" or "SERVICE" or "BUNDLE") ||
           string.IsNullOrWhiteSpace(d.Unit) || d.Unit.Trim().Length > 30 ||
           d.WarrantyMonths < 0 || d.WarrantyMonths > 240 || (d.Kind != "GOODS" && d.UsesImei) ||
           d.StandardPriceVnd < 0 || d.RenewalPriceVnd < 0)
            throw new InvalidOperationException("Nhóm, tên, loại, đơn vị tính, giá khai báo hoặc bảo hành không hợp lệ.");
    }

    public string Save(long actor, ProductDraft d)
    {
        Validate(d);
        return Write(actor, c =>
        {
            var hasStd = false;
            using (var ti = Sql(c, "PRAGMA table_info(products)"))
            using (var tr = ti.ExecuteReader())
            {
                while (tr.Read())
                {
                    if (string.Equals(tr.GetString(1), "standard_price_vnd", StringComparison.OrdinalIgnoreCase))
                    {
                        hasStd = true;
                        break;
                    }
                }
            }
            if (!hasStd)
                Execute(c, "ALTER TABLE products ADD COLUMN standard_price_vnd INTEGER NOT NULL DEFAULT 0");

            if (Count(c, "SELECT COUNT(*) FROM product_groups WHERE id=$id AND deleted_at IS NULL", ("$id", d.GroupId)) != 1)
                throw new InvalidOperationException("Nhóm sản phẩm không tồn tại.");
            var newProduct = !d.Id.HasValue;
            long id; string sku;
            if (newProduct)
            {
                sku = string.IsNullOrWhiteSpace(d.CustomSku) ? InputCatalog.NextSku(c) : d.CustomSku.Trim();
                if (Count(c, "SELECT COUNT(*) FROM products WHERE sku=$sku AND deleted_at IS NULL", ("$sku", sku)) > 0)
                    throw new InvalidOperationException($"Mã sản phẩm '{sku}' đã tồn tại.");
                Execute(c, """
                    INSERT INTO products(group_id,sku,name,standard_price_vnd,renewal_fee_vnd,warranty_months,is_serialized,is_active)
                    VALUES($group,$sku,$name,$std,$ren,$warranty,$imei,1)
                    """, ("$group", d.GroupId), ("$sku", sku), ("$name", d.Name.Trim()),
                    ("$std", d.StandardPriceVnd), ("$ren", d.RenewalPriceVnd),
                    ("$warranty", d.WarrantyMonths), ("$imei", d.UsesImei ? 1 : 0));
                id = Count(c, "SELECT last_insert_rowid()");
            }
            else
            {
                id = d.Id!.Value;
                using var q = Sql(c, """
                    SELECT p.sku,p.is_serialized,COALESCE(m.product_kind,'GOODS')
                    FROM products p LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
                    WHERE p.id=$id AND p.is_active=1 AND p.deleted_at IS NULL
                    """, ("$id", id));
                using var r = q.ExecuteReader();
                if (!r.Read()) throw new InvalidOperationException("Không tìm thấy sản phẩm còn hoạt động.");
                var oldSku = r.GetString(0); var oldImei = r.GetInt64(1) == 1; var oldKind = r.GetString(2); r.Close();
                sku = string.IsNullOrWhiteSpace(d.CustomSku) ? oldSku : d.CustomSku.Trim();
                if (!string.Equals(sku, oldSku, StringComparison.OrdinalIgnoreCase) &&
                    Count(c, "SELECT COUNT(*) FROM products WHERE sku=$sku AND id<>$id AND deleted_at IS NULL", ("$sku", sku), ("$id", id)) > 0)
                {
                    throw new InvalidOperationException($"Mã sản phẩm '{sku}' đã tồn tại.");
                }
                bool convertingQtyToImei = false;
                if (oldKind != d.Kind)
                {
                    var inUse = Count(c, "SELECT COUNT(*) FROM stock_units WHERE product_id=$id", ("$id", id)) +
                        Count(c, "SELECT COUNT(*) FROM quantity_movements WHERE product_id=$id", ("$id", id)) +
                        Count(c, "SELECT COUNT(*) FROM v7_orders WHERE product_id=$id", ("$id", id)) +
                        Count(c, "SELECT COUNT(*) FROM v7_order_lines WHERE product_id=$id", ("$id", id)) +
                        Count(c, "SELECT COUNT(*) FROM purchase_order_lines WHERE product_id=$id", ("$id", id));
                    if (inUse > 0) throw new InvalidOperationException("Sản phẩm đã phát sinh giao dịch; không thể đổi phân loại hàng hóa / dịch vụ.");
                }
                else if (oldImei != d.UsesImei)
                {
                    if (oldImei && !d.UsesImei)
                    {
                        var inUse = Count(c, "SELECT COUNT(*) FROM stock_units WHERE product_id=$id AND deleted_at IS NULL", ("$id", id)) +
                            Count(c, "SELECT COUNT(*) FROM activations WHERE product_id=$id AND deleted_at IS NULL", ("$id", id)) +
                            Count(c, "SELECT COUNT(*) FROM v7_order_lines WHERE product_id=$id AND deleted_at IS NULL", ("$id", id));
                        if (inUse > 0) throw new InvalidOperationException("Sản phẩm đã phát sinh thiết bị IMEI / đơn hàng; không thể tắt quản lý theo IMEI.");
                    }
                    else if (!oldImei && d.UsesImei && d.Kind == "GOODS")
                    {
                        convertingQtyToImei = true;
                    }
                }
                Execute(c, """
                    UPDATE products SET sku=$sku,group_id=$group,name=$name,standard_price_vnd=$std,renewal_fee_vnd=$ren,warranty_months=$warranty,is_serialized=$imei
                    WHERE id=$id
                    """, ("$sku", sku), ("$group", d.GroupId), ("$name", d.Name.Trim()),
                    ("$std", d.StandardPriceVnd), ("$ren", d.RenewalPriceVnd),
                    ("$warranty", d.WarrantyMonths), ("$imei", d.UsesImei ? 1 : 0), ("$id", id));
                if (convertingQtyToImei)
                {
                    ConvertQuantityProductToSerialized(c, id, actor > 0 ? actor : null);
                    DemoDb.NotifyDevicesChanged();
                }
            }
            Execute(c, """
                INSERT INTO product_catalog_metadata(product_id,product_kind,unit,source_tag)
                VALUES($id,$kind,$unit,'MANUAL')
                ON CONFLICT(product_id) DO UPDATE SET product_kind=excluded.product_kind,unit=excluded.unit
                """, ("$id", id), ("$kind", d.Kind), ("$unit", d.Unit.Trim()));
            Execute(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,$action,'PRODUCT',$id,$sku)",
                ("$actor", actor), ("$action", newProduct ? "CREATE" : "UPDATE"), ("$id", id), ("$sku", sku));
            return sku;
        });
    }

    public void Disable(long actor, long productId)
    {
        Write(actor, c =>
        {
            if (Count(c, "SELECT COUNT(*) FROM products WHERE id=$id AND is_active=1 AND deleted_at IS NULL", ("$id", productId)) == 0)
                throw new InvalidOperationException("Sản phẩm không tồn tại hoặc đã ngừng sử dụng.");
            if (Count(c, "SELECT COUNT(*) FROM stock_units WHERE product_id=$id AND deleted_at IS NULL AND status IN ('IN_STOCK','CONSIGNED','TECHNICIAN')", ("$id", productId)) > 0 ||
               Count(c, "SELECT COUNT(*) FROM (SELECT warehouse_id,SUM(delta_qty) AS qty FROM quantity_movements WHERE product_id=$id AND deleted_at IS NULL GROUP BY warehouse_id HAVING qty<>0)", ("$id", productId)) > 0)
                throw new InvalidOperationException("Sản phẩm còn tồn kho, cần xử lý tồn trước khi ngừng sử dụng.");
            Execute(c, "UPDATE products SET is_active=0 WHERE id=$id", ("$id", productId));
            Execute(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,'DISABLE','PRODUCT',$id,'Ngừng kinh doanh')",
                ("$actor", actor), ("$id", productId));
            return 0;
        });
    }

    public void SoftDelete(long actor, long productId)
    {
        Write(actor, c =>
        {
            if (Count(c, "SELECT COUNT(*) FROM products WHERE id=$id AND deleted_at IS NULL", ("$id", productId)) != 1)
                throw new InvalidOperationException("Sản phẩm không tồn tại hoặc đã xóa.");
            var completedOrders = Count(c, @"SELECT COUNT(DISTINCT o.id)
                FROM v7_orders o
                LEFT JOIN v7_order_lines l ON l.order_id=o.id AND l.deleted_at IS NULL
                WHERE o.deleted_at IS NULL AND o.status='COMPLETED' AND (o.product_id=$id OR l.product_id=$id)", ("$id", productId));
            if (completedOrders > 0)
                throw new InvalidOperationException($"Sản phẩm đã phát sinh {completedOrders} đơn hàng ĐÃ HOÀN THÀNH, không được phép xóa mềm.");
            if (Count(c, "SELECT COUNT(*) FROM activations WHERE product_id=$id AND deleted_at IS NULL", ("$id", productId)) > 0)
                throw new InvalidOperationException("Sản phẩm đang có thiết bị đã kích hoạt hiệu lực, không được phép xóa mềm.");
            if (Count(c, "SELECT COUNT(*) FROM stock_units WHERE product_id=$id AND deleted_at IS NULL AND status IN ('IN_STOCK','CONSIGNED','TECHNICIAN')", ("$id", productId)) > 0 ||
               Count(c, "SELECT COUNT(*) FROM (SELECT warehouse_id,SUM(delta_qty) AS qty FROM quantity_movements WHERE product_id=$id AND deleted_at IS NULL GROUP BY warehouse_id HAVING qty<>0)", ("$id", productId)) > 0)
                throw new InvalidOperationException("Sản phẩm còn tồn kho, không thể xóa. Hãy xử lý tồn trước.");
            Execute(c, "UPDATE products SET deleted_at=CURRENT_TIMESTAMP, deleted_by=$actor, is_active=0 WHERE id=$id AND deleted_at IS NULL",
                ("$actor", actor > 0 ? actor : null), ("$id", productId));
            Execute(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,'DELETE','PRODUCT',$id,'Xóa mềm sản phẩm')",
                ("$actor", actor), ("$id", productId));
            return 0;
        });
    }

    private static string Str(SqliteConnection c, string text, params (string Key, object? Value)[] p)
    {
        using var q = Sql(c, text, p);
        return Convert.ToString(q.ExecuteScalar()) ?? "";
    }

    private static bool TableExists(SqliteConnection c, string table) =>
        Count(c, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND LOWER(name)=LOWER($t)", ("$t", table)) > 0;

    private static bool HasCol(SqliteConnection c, string table, string col)
    {
        if (!TableExists(c, table)) return false;
        using var q = Sql(c, $"PRAGMA table_info(\"{table.Replace("\"", "\"\"")}\")");
        using var r = q.ExecuteReader();
        while (r.Read())
        {
            if (string.Equals(r.GetString(1), col, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void UpsertOrderStockEffect(SqliteConnection c, long orderId, long stockUnitId, bool hasEffDel)
    {
        if (orderId <= 0 || stockUnitId <= 0) return;
        var existingId = Count(c, "SELECT COALESCE((SELECT id FROM v7_stock_effects WHERE stock_unit_id=$s LIMIT 1), 0)", ("$s", stockUnitId));
        if (existingId > 0)
        {
            if (hasEffDel)
                Execute(c, "UPDATE v7_stock_effects SET order_id=$o, deleted_at=NULL, deleted_by=NULL WHERE id=$id", ("$o", orderId), ("$id", existingId));
            else
                Execute(c, "UPDATE v7_stock_effects SET order_id=$o WHERE id=$id", ("$o", orderId), ("$id", existingId));
        }
        else
        {
            Execute(c, "INSERT INTO v7_stock_effects(order_id,stock_unit_id) VALUES($o,$s)", ("$o", orderId), ("$s", stockUnitId));
        }
    }

    /// <summary>
    /// Nâng cấp sản phẩm Hàng hóa từ Quản lý theo Số lượng (is_serialized = 0) sang Quản lý theo IMEI (is_serialized = 1):
    /// - Tách toàn bộ dòng đơn hàng có SL &gt; 1 thành từng dòng lẻ SL = 1 để nhập riêng từng IMEI &amp; Biển số xe.
    /// - Đơn đã hoàn thành (SO7 / TM7) chuyển sang trạng thái "Đã hoàn thành (Chờ nhập X IMEI)" giữ nguyên 100% Hóa đơn &amp; Công nợ, sẵn sàng bấm "Bổ sung IMEI" kích hoạt lên bảng Thiết bị.
    /// - Đơn ký gửi (KG7) chuyển sang giữ từng suất thiết bị CONSIGNED / TECHNICIAN SL = 1.
    /// - Tồn kho số lượng khả dụng còn lại chuyển sang các suất stock_units IN_STOCK (KHO-...) và lưu trữ mềm sổ quantity_movements cũ để không tính trùng tồn kho / công nợ NCC.
    /// </summary>
    public static void ConvertQuantityProductToSerialized(SqliteConnection c, long productId, long? actor)
    {
        if (productId <= 0 || !TableExists(c, "products")) return;

        var hasProdDel = HasCol(c, "products", "deleted_at");
        var hasBaseCost = HasCol(c, "products", "base_cost_vnd");
        string sku = "";
        long baseCost = 0;
        using (var pq = Sql(c, $@"SELECT sku, {(hasBaseCost ? "COALESCE(base_cost_vnd,0)" : "0")}
            FROM products WHERE id=$id {(hasProdDel ? "AND deleted_at IS NULL" : "")}", ("$id", productId)))
        using (var pr = pq.ExecuteReader())
        {
            if (!pr.Read()) return;
            sku = pr.GetString(0);
            baseCost = pr.GetInt64(1);
        }

        Execute(c, "UPDATE products SET is_serialized=1 WHERE id=$id", ("$id", productId));

        if (!TableExists(c, "stock_units") || !TableExists(c, "v7_orders") || !TableExists(c, "v7_order_lines"))
            return;

        var hasSuDel = HasCol(c, "stock_units", "deleted_at");
        var hasSuSup = HasCol(c, "stock_units", "supplier_id");
        var hasSuConsignCols = HasCol(c, "stock_units", "consigned_order_id");
        var hasOrdDel = HasCol(c, "v7_orders", "deleted_at");
        var hasOrdKind = HasCol(c, "v7_orders", "order_kind");
        var hasOrdParentKg = HasCol(c, "v7_orders", "parent_consignment_order_id");
        var hasLineDel = HasCol(c, "v7_order_lines", "deleted_at");
        var hasLineConsign = HasCol(c, "v7_order_lines", "consignment_line_status");
        var hasLineSup = HasCol(c, "v7_order_lines", "supplier_id");
        var hasLineCustomCost = HasCol(c, "v7_order_lines", "is_custom_cost");
        var hasWhDel = HasCol(c, "warehouses", "deleted_at");
        var hasEffTable = TableExists(c, "v7_stock_effects");
        var hasEffDel = hasEffTable && HasCol(c, "v7_stock_effects", "deleted_at");
        var hasInvTx = TableExists(c, "inventory_transactions") && TableExists(c, "inventory_transaction_lines");

        var defaultWh = TableExists(c, "warehouses")
            ? Count(c, $"SELECT COALESCE((SELECT id FROM warehouses {(hasWhDel ? "WHERE deleted_at IS NULL" : "")} ORDER BY id ASC LIMIT 1), 1)")
            : 1L;

        // 1. Khôi phục hàng đợi lô NCC & Giá vốn từ các hóa đơn PURCHASE thực tế đã ghi nhận (tránh sinh trùng công nợ NCC khi ReconcileAccountingData chạy)
        var supplierUnits = new Queue<(long? SupId, long UnitCost)>();
        if (TableExists(c, "invoices") && TableExists(c, "invoice_lines"))
        {
            var hasInvDel = HasCol(c, "invoices", "deleted_at");
            var hasIlDel = HasCol(c, "invoice_lines", "deleted_at");
            var hasInvOrd = HasCol(c, "invoices", "v7_order_id");
            var hasInvRen = HasCol(c, "invoices", "renewal_id");
            using var iq = Sql(c, $@"
                SELECT i.supplier_id, COALESCE(il.quantity, 0), COALESCE(il.unit_price_vnd, 0)
                FROM invoices i
                JOIN invoice_lines il ON il.invoice_id = i.id
                WHERE i.invoice_type IN ('PURCHASE','SUPPLIER')
                  AND COALESCE(i.status,'') <> 'VOID'
                  AND i.supplier_id IS NOT NULL
                  AND il.product_id = $p
                  {(hasInvOrd ? "AND COALESCE(i.v7_order_id,0) = 0" : "")}
                  {(hasInvRen ? "AND COALESCE(i.renewal_id,0) = 0" : "")}
                  {(hasInvDel ? "AND i.deleted_at IS NULL" : "")}
                  {(hasIlDel ? "AND il.deleted_at IS NULL" : "")}
                ORDER BY i.id ASC, il.id ASC", ("$p", productId));
            using var ir = iq.ExecuteReader();
            while (ir.Read())
            {
                var supId = ir.GetInt64(0);
                var qty = ir.GetInt64(1);
                var cost = ir.GetInt64(2);
                for (long k = 0; k < qty && supplierUnits.Count < 5000; k++)
                    supplierUnits.Enqueue((supId > 0 ? supId : null, cost > 0 ? cost : baseCost));
            }
        }

        long? fallbackSupId = null;
        long fallbackCost = baseCost;
        if (TableExists(c, "v7_supplier_group_prices") && TableExists(c, "suppliers"))
        {
            var hasGpDel = HasCol(c, "v7_supplier_group_prices", "deleted_at");
            var hasSupDel = HasCol(c, "suppliers", "deleted_at");
            using var fq = Sql(c, $@"
                SELECT s.id, COALESCE(gp.unit_cost_vnd, 0)
                FROM v7_supplier_group_prices gp
                JOIN suppliers s ON s.group_id = gp.supplier_group_id
                LEFT JOIN supplier_groups sg ON sg.id = s.group_id
                WHERE gp.product_id = $p
                  {(hasGpDel ? "AND gp.deleted_at IS NULL" : "")}
                  {(hasSupDel ? "AND s.deleted_at IS NULL" : "")}
                  AND UPPER(COALESCE(sg.code,'')) <> 'HOANTRA'
                  AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%'
                ORDER BY gp.effective_from DESC, s.id ASC LIMIT 1", ("$p", productId));
            using var fr = fq.ExecuteReader();
            if (fr.Read())
            {
                fallbackSupId = fr.GetInt64(0);
                if (fr.GetInt64(1) > 0) fallbackCost = fr.GetInt64(1);
            }
        }

        (long? SupId, long UnitCost) PopSupplierBatch()
        {
            if (supplierUnits.Count > 0)
            {
                var b = supplierUnits.Dequeue();
                return (b.SupId, b.UnitCost > 0 ? b.UnitCost : fallbackCost);
            }
            return (fallbackSupId, fallbackCost);
        }

        int convSeq = 1;
        string NextConvPlaceholderImei()
        {
            while (true)
            {
                var candidate = $"KHO-{productId}-CONV-{convSeq:D3}";
                convSeq++;
                if (Count(c, "SELECT COUNT(*) FROM stock_units WHERE UPPER(imei)=UPPER($i)", ("$i", candidate)) == 0)
                    return candidate;
            }
        }

        long InsertConvertedStockUnit(
            string placeholderImei,
            long? supId,
            string status,
            long? warehouseId,
            long? customerId,
            long? employeeId = null,
            long? consignedOrderId = null,
            string consignedHolderType = "",
            long? consignedSupplierId = null,
            string consignedHolderName = "")
        {
            if (hasSuSup && hasSuConsignCols)
            {
                Execute(c, @"INSERT INTO stock_units(product_id,imei,supplier_id,status,warehouse_id,customer_id,employee_id,consigned_order_id,consigned_holder_type,consigned_supplier_id,consigned_holder_name)
                    VALUES($p,$imei,$sup,$st,$w,$cust,$emp,$cOrd,$cType,$cSup,$cName)",
                    ("$p", productId), ("$imei", placeholderImei), ("$sup", supId), ("$st", status),
                    ("$w", warehouseId), ("$cust", customerId), ("$emp", employeeId),
                    ("$cOrd", consignedOrderId), ("$cType", consignedHolderType ?? ""), ("$cSup", consignedSupplierId), ("$cName", consignedHolderName ?? ""));
            }
            else if (hasSuSup)
            {
                Execute(c, @"INSERT INTO stock_units(product_id,imei,supplier_id,status,warehouse_id,customer_id,employee_id)
                    VALUES($p,$imei,$sup,$st,$w,$cust,$emp)",
                    ("$p", productId), ("$imei", placeholderImei), ("$sup", supId), ("$st", status),
                    ("$w", warehouseId), ("$cust", customerId), ("$emp", employeeId));
            }
            else
            {
                Execute(c, @"INSERT INTO stock_units(product_id,imei,status,warehouse_id,customer_id,employee_id)
                    VALUES($p,$imei,$st,$w,$cust,$emp)",
                    ("$p", productId), ("$imei", placeholderImei), ("$st", status),
                    ("$w", warehouseId), ("$cust", customerId), ("$emp", employeeId));
            }
            return Count(c, "SELECT last_insert_rowid()");
        }

        void LogInventoryMovement(string prefix, string movementType, long whId, long? custId, long? empId, long stockUnitId, long unitCost, string note)
        {
            if (!hasInvTx || stockUnitId <= 0) return;
            var txCode = $"{prefix}-{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}";
            Execute(c, @"INSERT INTO inventory_transactions(code,movement_type,warehouse_id,customer_id,employee_id,actor_user_id,notes)
                VALUES($code,$mt,$w,$cust,$emp,$actor,$note)",
                ("$code", txCode), ("$mt", movementType), ("$w", whId > 0 ? whId : defaultWh),
                ("$cust", custId), ("$emp", empId),
                ("$actor", actor is > 0 ? actor : null), ("$note", note));
            var txId = Count(c, "SELECT last_insert_rowid()");
            Execute(c, @"INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd)
                VALUES($t,$s,$p,$cost)",
                ("$t", txId), ("$s", stockUnitId), ("$p", productId), ("$cost", Math.Max(0, unitCost)));
        }

        // 2. Đọc số dư tồn kho khả dụng dương còn lại trên quantity_movements trước khi chuyển sang stock_units
        var netWarehouseBalances = new List<(long WhId, long Qty)>();
        if (TableExists(c, "quantity_movements"))
        {
            var hasQmDel = HasCol(c, "quantity_movements", "deleted_at");
            using var bq = Sql(c, $@"
                SELECT warehouse_id, COALESCE(SUM(delta_qty), 0) AS bal
                FROM quantity_movements
                WHERE product_id = $p {(hasQmDel ? "AND deleted_at IS NULL" : "")}
                GROUP BY warehouse_id
                HAVING COALESCE(SUM(delta_qty), 0) > 0
                ORDER BY warehouse_id ASC", ("$p", productId));
            using var br = bq.ExecuteReader();
            while (br.Read())
                netWarehouseBalances.Add((br.GetInt64(0), br.GetInt64(1)));
        }

        var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        int convertedConsignedUnits = 0;
        int convertedInstalledUnits = 0;
        int convertedInStockUnits = 0;

        using (AuditRuntime.AllowCompletedOrderSync())
        {
            var preAssignedByChildOrder = new Dictionary<long, Queue<(long ParentKgId, long StockUnitId, long UnitCost)>>();

            // 3A. Chuyển đổi các dòng Đơn ký gửi (KG7 · CONSIGNMENT) từ Số lượng gộp sang từng dòng lẻ SL = 1 gắn stock_units
            if (hasOrdKind && hasLineConsign)
            {
                var hasConsignHolderCols = HasCol(c, "v7_orders", "consignment_holder_type");
                var rawKgLines = new List<(
                    long LineId, long OrderId, string OrderCode, long Qty, long Price, long Cost,
                    string LineStatus, long ConsumedByOrderId, string ReturnedAt, long? ReturnedWhId, long ExistingSid,
                    long CustId, long WhId, string HolderType, long? EmpId, long? ConsignSupId, string HolderName)>();

                using (var kq = Sql(c, $@"
                    SELECT l.id, o.id, o.code, l.quantity, l.unit_price_vnd, l.unit_cost_snapshot_vnd,
                           COALESCE(l.consignment_line_status,'HELD'), COALESCE(l.consumed_by_order_id,0),
                           COALESCE(l.returned_at,''), l.returned_warehouse_id, COALESCE(l.stock_unit_id,0),
                           o.customer_id, COALESCE(o.warehouse_id,0),
                           {(hasConsignHolderCols ? "COALESCE(o.consignment_holder_type,'CUSTOMER')" : "'CUSTOMER'")},
                           o.installer_employee_id,
                           {(hasConsignHolderCols ? "o.consignment_supplier_id" : "NULL")},
                           COALESCE(o.installer,'')
                    FROM v7_order_lines l
                    JOIN v7_orders o ON o.id = l.order_id
                    WHERE l.product_id = $p
                      AND o.order_kind = 'CONSIGNMENT'
                      AND o.status <> 'CANCELLED'
                      {(hasOrdDel ? "AND o.deleted_at IS NULL" : "")}
                      {(hasLineDel ? "AND l.deleted_at IS NULL" : "")}
                    ORDER BY o.id ASC, l.id ASC", ("$p", productId)))
                using (var kr = kq.ExecuteReader())
                {
                    while (kr.Read())
                    {
                        rawKgLines.Add((
                            kr.GetInt64(0), kr.GetInt64(1), kr.GetString(2), kr.GetInt64(3), kr.GetInt64(4), kr.GetInt64(5),
                            kr.GetString(6), kr.GetInt64(7),
                            kr.GetString(8), kr.IsDBNull(9) ? null : kr.GetInt64(9), kr.GetInt64(10),
                            kr.GetInt64(11), kr.GetInt64(12),
                            kr.GetString(13), kr.IsDBNull(14) ? null : kr.GetInt64(14),
                            kr.IsDBNull(15) ? null : kr.GetInt64(15), kr.GetString(16)));
                    }
                }

                var unitKgLines = new List<(
                    long LineId, long OrderId, string OrderCode, long Price, long Cost,
                    string LineStatus, long ConsumedByOrderId, long ExistingSid,
                    long CustId, long WhId, string HolderType, long? EmpId, long? ConsignSupId, string HolderName)>();

                foreach (var kl in rawKgLines)
                {
                    if (kl.Qty > 1)
                    {
                        Execute(c, "UPDATE v7_order_lines SET quantity=1 WHERE id=$lid", ("$lid", kl.LineId));
                        unitKgLines.Add((kl.LineId, kl.OrderId, kl.OrderCode, kl.Price, kl.Cost, kl.LineStatus, kl.ConsumedByOrderId, kl.ExistingSid, kl.CustId, kl.WhId, kl.HolderType, kl.EmpId, kl.ConsignSupId, kl.HolderName));
                        for (long i = 1; i < kl.Qty; i++)
                        {
                            Execute(c, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,consignment_line_status,consumed_by_order_id,returned_at,returned_warehouse_id)
                                VALUES($o,$p,1,$price,$cost,$st,$child,$retAt,$retWh)",
                                ("$o", kl.OrderId), ("$p", productId), ("$price", kl.Price), ("$cost", kl.Cost),
                                ("$st", kl.LineStatus), ("$child", kl.ConsumedByOrderId > 0 ? kl.ConsumedByOrderId : null),
                                ("$retAt", kl.ReturnedAt), ("$retWh", kl.ReturnedWhId));
                            var newLid = Count(c, "SELECT last_insert_rowid()");
                            unitKgLines.Add((newLid, kl.OrderId, kl.OrderCode, kl.Price, kl.Cost, kl.LineStatus, kl.ConsumedByOrderId, 0, kl.CustId, kl.WhId, kl.HolderType, kl.EmpId, kl.ConsignSupId, kl.HolderName));
                        }
                    }
                    else
                    {
                        unitKgLines.Add((kl.LineId, kl.OrderId, kl.OrderCode, kl.Price, kl.Cost, kl.LineStatus, kl.ConsumedByOrderId, kl.ExistingSid, kl.CustId, kl.WhId, kl.HolderType, kl.EmpId, kl.ConsignSupId, kl.HolderName));
                    }
                }

                var touchedKgOrders = new HashSet<long>();
                foreach (var ul in unitKgLines)
                {
                    if (ul.ExistingSid > 0) continue;
                    var effWh = ul.WhId > 0 ? ul.WhId : defaultWh;
                    var isTech = string.Equals(ul.HolderType, "TECHNICIAN", StringComparison.OrdinalIgnoreCase);
                    var holdStatus = isTech ? "TECHNICIAN" : "CONSIGNED";
                    var outMoveType = isTech ? "TECH_OUT" : "CONSIGN_OUT";
                    var normSt = string.IsNullOrWhiteSpace(ul.LineStatus) ? "HELD" : ul.LineStatus.Trim().ToUpperInvariant();

                    if (normSt == "HELD")
                    {
                        var (supId, batchCost) = PopSupplierBatch();
                        var effCost = ul.Cost > 0 ? ul.Cost : batchCost;
                        var pImei = NextConvPlaceholderImei();
                        var uid = InsertConvertedStockUnit(
                            pImei, supId, holdStatus, warehouseId: null,
                            customerId: isTech ? null : ul.CustId,
                            employeeId: isTech ? ul.EmpId : null,
                            consignedOrderId: ul.OrderId,
                            consignedHolderType: ul.HolderType,
                            consignedSupplierId: ul.ConsignSupId,
                            consignedHolderName: ul.HolderName);
                        LogInventoryMovement("NKC", "RECEIVE", effWh, null, null, uid, effCost, $"Chuyển đổi sang quản lý IMEI [{sku}] (Đơn ký gửi {ul.OrderCode})");
                        LogInventoryMovement("XKC", outMoveType, effWh, isTech ? null : ul.CustId, isTech ? ul.EmpId : null, uid, effCost, $"Xuất ký gửi theo đơn {ul.OrderCode} (Chuyển đổi IMEI)");
                        Execute(c, "UPDATE v7_order_lines SET stock_unit_id=$sid, unit_cost_snapshot_vnd=$cost, imei=NULL WHERE id=$lid",
                            ("$sid", uid), ("$cost", effCost), ("$lid", ul.LineId));
                        convertedConsignedUnits++;
                        touchedKgOrders.Add(ul.OrderId);
                    }
                    else if (normSt == "INSTALLED")
                    {
                        var (supId, batchCost) = PopSupplierBatch();
                        var effCost = ul.Cost > 0 ? ul.Cost : batchCost;
                        var pImei = NextConvPlaceholderImei();
                        var targetCust = ul.ConsumedByOrderId > 0
                            ? Count(c, "SELECT COALESCE((SELECT customer_id FROM v7_orders WHERE id=$o), $fallback)", ("$o", ul.ConsumedByOrderId), ("$fallback", ul.CustId))
                            : ul.CustId;
                        var uid = InsertConvertedStockUnit(
                            pImei, supId, "INSTALLED", warehouseId: null,
                            customerId: targetCust > 0 ? targetCust : ul.CustId,
                            employeeId: null,
                            consignedOrderId: ul.OrderId,
                            consignedHolderType: ul.HolderType,
                            consignedSupplierId: ul.ConsignSupId,
                            consignedHolderName: ul.HolderName);
                        LogInventoryMovement("NKC", "RECEIVE", effWh, null, null, uid, effCost, $"Chuyển đổi sang quản lý IMEI [{sku}] (Đơn ký gửi {ul.OrderCode})");
                        LogInventoryMovement("XKC", outMoveType, effWh, isTech ? null : ul.CustId, isTech ? ul.EmpId : null, uid, effCost, $"Xuất ký gửi theo đơn {ul.OrderCode} (Chuyển đổi IMEI)");
                        LogInventoryMovement("XLC", "SALE_OUT", effWh, targetCust > 0 ? targetCust : ul.CustId, null, uid, effCost, $"Nghiệm thu lắp đặt từ đơn ký gửi {ul.OrderCode} (Chờ bổ sung IMEI)");
                        Execute(c, "UPDATE v7_order_lines SET stock_unit_id=$sid, unit_cost_snapshot_vnd=$cost, imei=NULL WHERE id=$lid",
                            ("$sid", uid), ("$cost", effCost), ("$lid", ul.LineId));
                        if (ul.ConsumedByOrderId > 0)
                        {
                            if (!preAssignedByChildOrder.TryGetValue(ul.ConsumedByOrderId, out var q))
                            {
                                q = new Queue<(long, long, long)>();
                                preAssignedByChildOrder[ul.ConsumedByOrderId] = q;
                            }
                            q.Enqueue((ul.OrderId, uid, effCost));
                        }
                        convertedInstalledUnits++;
                        touchedKgOrders.Add(ul.OrderId);
                    }
                }

                foreach (var kgId in touchedKgOrders)
                {
                    var sumKgCost = Count(c, $"SELECT COALESCE(SUM(quantity * unit_cost_snapshot_vnd), 0) FROM v7_order_lines WHERE order_id=$o {(hasLineDel ? "AND deleted_at IS NULL" : "")}", ("$o", kgId));
                    Execute(c, "UPDATE v7_orders SET unit_cost_snapshot_vnd=$c, imei=NULL WHERE id=$o", ("$c", sumKgCost), ("$o", kgId));
                }
            }

            // 3B. Chuyển đổi luồng các Đơn lắp đặt / Đơn thương mại ĐÃ HOÀN THÀNH (SO7 / TM7 · COMPLETED):
            //     Tách dòng SL > 1 thành từng dòng SL = 1, gắn suất giữ chỗ KHO-...-CONV và chuyển sang "Đã hoàn thành (Chờ nhập X IMEI)" giữ nguyên 100% Công nợ
            var rawCompletedLines = new List<(
                long LineId, long OrderId, string OrderCode, long Qty, long Price, long Cost, long Fee,
                string Imei, string Plate, string Vin, long ExistingSid, long ExistingActId, long? LineSupId, long IsCustCost,
                long CustId, long WhId, bool DeductStock, string HeaderPlate)>();

            using (var cq = Sql(c, $@"
                SELECT l.id, o.id, o.code, l.quantity, l.unit_price_vnd, l.unit_cost_snapshot_vnd, COALESCE(l.installer_fee_vnd,0),
                       COALESCE(l.imei,''), COALESCE(l.plate_no,''), COALESCE(l.vin_no,''),
                       COALESCE(l.stock_unit_id,0), COALESCE(l.activation_id,0),
                       {(hasLineSup ? "l.supplier_id" : "NULL")},
                       {(hasLineCustomCost ? "COALESCE(l.is_custom_cost,0)" : "0")},
                       o.customer_id, COALESCE(o.warehouse_id,0), COALESCE(o.deduct_stock,1), COALESCE(o.plate_no,'')
                FROM v7_order_lines l
                JOIN v7_orders o ON o.id = l.order_id
                WHERE l.product_id = $p
                  AND o.status = 'COMPLETED'
                  {(hasOrdKind ? "AND COALESCE(o.order_kind,'INSTALL') IN ('INSTALL','COMMERCIAL')" : "")}
                  {(hasOrdDel ? "AND o.deleted_at IS NULL" : "")}
                  {(hasLineDel ? "AND l.deleted_at IS NULL" : "")}
                ORDER BY o.id ASC, l.id ASC", ("$p", productId)))
            using (var cr = cq.ExecuteReader())
            {
                while (cr.Read())
                {
                    rawCompletedLines.Add((
                        cr.GetInt64(0), cr.GetInt64(1), cr.GetString(2), cr.GetInt64(3), cr.GetInt64(4), cr.GetInt64(5), cr.GetInt64(6),
                        cr.GetString(7), cr.GetString(8), cr.GetString(9),
                        cr.GetInt64(10), cr.GetInt64(11),
                        cr.IsDBNull(12) ? null : cr.GetInt64(12), cr.GetInt64(13),
                        cr.GetInt64(14), cr.GetInt64(15), cr.GetInt64(16) == 1, cr.GetString(17)));
                }
            }

            var unitCompletedLines = new List<(
                long LineId, long OrderId, string OrderCode, long Price, long Cost,
                string Imei, string Plate, string Vin, long ExistingSid, long ExistingActId,
                long CustId, long WhId, bool DeductStock)>();

            foreach (var cl in rawCompletedLines)
            {
                var effPlate = !string.IsNullOrWhiteSpace(cl.Plate)
                    ? cl.Plate
                    : (cl.Qty == 1 && !string.IsNullOrWhiteSpace(cl.HeaderPlate) && !cl.HeaderPlate.Contains(',') ? cl.HeaderPlate.Trim() : "");

                if (cl.Qty > 1)
                {
                    var baseFee = cl.Fee / cl.Qty;
                    var firstFee = baseFee + (cl.Fee % cl.Qty);
                    Execute(c, "UPDATE v7_order_lines SET quantity=1, installer_fee_vnd=$fee, plate_no=$pl WHERE id=$lid",
                        ("$fee", firstFee), ("$pl", cl.Plate), ("$lid", cl.LineId));
                    unitCompletedLines.Add((cl.LineId, cl.OrderId, cl.OrderCode, cl.Price, cl.Cost, cl.Imei, cl.Plate, cl.Vin, cl.ExistingSid, cl.ExistingActId, cl.CustId, cl.WhId, cl.DeductStock));

                    for (long i = 1; i < cl.Qty; i++)
                    {
                        if (hasLineSup && hasLineCustomCost)
                        {
                            Execute(c, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,installer_fee_vnd,imei,plate_no,vin_no,supplier_id,is_custom_cost)
                                VALUES($o,$p,1,$price,$cost,$fee,NULL,'','',$sup,$custCost)",
                                ("$o", cl.OrderId), ("$p", productId), ("$price", cl.Price), ("$cost", cl.Cost), ("$fee", baseFee),
                                ("$sup", cl.LineSupId), ("$custCost", cl.IsCustCost));
                        }
                        else
                        {
                            Execute(c, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,installer_fee_vnd,imei,plate_no,vin_no)
                                VALUES($o,$p,1,$price,$cost,$fee,NULL,'','')",
                                ("$o", cl.OrderId), ("$p", productId), ("$price", cl.Price), ("$cost", cl.Cost), ("$fee", baseFee));
                        }
                        var newLid = Count(c, "SELECT last_insert_rowid()");
                        unitCompletedLines.Add((newLid, cl.OrderId, cl.OrderCode, cl.Price, cl.Cost, "", "", "", 0, 0, cl.CustId, cl.WhId, cl.DeductStock));
                    }
                }
                else
                {
                    if (effPlate != cl.Plate)
                        Execute(c, "UPDATE v7_order_lines SET plate_no=$pl WHERE id=$lid", ("$pl", effPlate), ("$lid", cl.LineId));
                    unitCompletedLines.Add((cl.LineId, cl.OrderId, cl.OrderCode, cl.Price, cl.Cost, cl.Imei, effPlate, cl.Vin, cl.ExistingSid, cl.ExistingActId, cl.CustId, cl.WhId, cl.DeductStock));
                }
            }

            foreach (var ordGrp in unitCompletedLines.GroupBy(x => x.OrderId))
            {
                var ordId = ordGrp.Key;
                bool forceDeduct = false;
                long inferredParentKg = 0;

                foreach (var ul in ordGrp)
                {
                    if (ul.ExistingActId > 0 || !string.IsNullOrWhiteSpace(ul.Imei))
                        continue;

                    if (ul.ExistingSid <= 0)
                    {
                        if (preAssignedByChildOrder.TryGetValue(ordId, out var preQ) && preQ.Count > 0)
                        {
                            var pre = preQ.Dequeue();
                            inferredParentKg = pre.ParentKgId;
                            forceDeduct = true;
                            var effCost = ul.Cost > 0 ? ul.Cost : pre.UnitCost;
                            if (hasEffTable)
                                UpsertOrderStockEffect(c, ordId, pre.StockUnitId, hasEffDel);
                            Execute(c, "UPDATE v7_order_lines SET stock_unit_id=$sid, unit_cost_snapshot_vnd=$cost, imei=NULL WHERE id=$lid",
                                ("$sid", pre.StockUnitId), ("$cost", effCost), ("$lid", ul.LineId));
                        }
                        else if (ul.DeductStock)
                        {
                            var effWh = ul.WhId > 0 ? ul.WhId : defaultWh;
                            var (supId, batchCost) = PopSupplierBatch();
                            var effCost = ul.Cost > 0 ? ul.Cost : batchCost;
                            var pImei = NextConvPlaceholderImei();
                            var uid = InsertConvertedStockUnit(pImei, supId, "INSTALLED", warehouseId: null, customerId: ul.CustId);
                            LogInventoryMovement("NKC", "RECEIVE", effWh, null, null, uid, effCost, $"Chuyển đổi sang quản lý IMEI [{sku}] (Đơn hoàn thành {ul.OrderCode})");
                            LogInventoryMovement("XLC", "SALE_OUT", effWh, ul.CustId, null, uid, effCost, $"Xuất lắp đặt theo đơn {ul.OrderCode} (Chờ bổ sung IMEI)");
                            if (hasEffTable)
                                UpsertOrderStockEffect(c, ordId, uid, hasEffDel);
                            Execute(c, "UPDATE v7_order_lines SET stock_unit_id=$sid, unit_cost_snapshot_vnd=$cost, imei=NULL WHERE id=$lid",
                                ("$sid", uid), ("$cost", effCost), ("$lid", ul.LineId));
                            convertedInstalledUnits++;
                        }
                        else
                        {
                            Execute(c, "UPDATE v7_order_lines SET imei=NULL WHERE id=$lid", ("$lid", ul.LineId));
                        }
                    }
                }

                // Cập nhật header đơn hoàn thành sang 'CHỜ-NHẬP-IMEI' (nếu chưa có IMEI thật), bảo toàn tuyệt đối unit_price_vnd & Hóa đơn SALE/PURCHASE
                var activeRealImeis = new List<string>();
                using (var riq = Sql(c, $@"SELECT TRIM(COALESCE(imei,'')) FROM v7_order_lines
                    WHERE order_id=$o {(hasLineDel ? "AND deleted_at IS NULL" : "")} AND imei IS NOT NULL AND TRIM(imei)<>''
                    ORDER BY id ASC", ("$o", ordId)))
                using (var rir = riq.ExecuteReader())
                {
                    while (rir.Read())
                    {
                        var im = rir.GetString(0);
                        if (!string.IsNullOrWhiteSpace(im)) activeRealImeis.Add(im);
                    }
                }

                var nextHdrImei = activeRealImeis.Count > 0 ? string.Join(", ", activeRealImeis) : "CHỜ-NHẬP-IMEI";
                var updatedOrderCost = Count(c, $"SELECT COALESCE(SUM(quantity * unit_cost_snapshot_vnd), 0) FROM v7_order_lines WHERE order_id=$o {(hasLineDel ? "AND deleted_at IS NULL" : "")}", ("$o", ordId));
                var updatedOrderQty = Count(c, $"SELECT COALESCE(SUM(quantity), 1) FROM v7_order_lines WHERE order_id=$o {(hasLineDel ? "AND deleted_at IS NULL" : "")}", ("$o", ordId));

                if (hasOrdParentKg && inferredParentKg > 0)
                {
                    Execute(c, @"UPDATE v7_orders
                        SET imei=$im,
                            quantity=$qty,
                            unit_cost_snapshot_vnd=$cost,
                            deduct_stock=CASE WHEN $fded=1 THEN 1 ELSE deduct_stock END,
                            parent_consignment_order_id=COALESCE(parent_consignment_order_id, $pkg)
                        WHERE id=$o",
                        ("$im", nextHdrImei), ("$qty", updatedOrderQty), ("$cost", updatedOrderCost),
                        ("$fded", forceDeduct ? 1 : 0), ("$pkg", inferredParentKg), ("$o", ordId));
                }
                else
                {
                    Execute(c, @"UPDATE v7_orders
                        SET imei=$im,
                            quantity=$qty,
                            unit_cost_snapshot_vnd=$cost,
                            deduct_stock=CASE WHEN $fded=1 THEN 1 ELSE deduct_stock END
                        WHERE id=$o",
                        ("$im", nextHdrImei), ("$qty", updatedOrderQty), ("$cost", updatedOrderCost),
                        ("$fded", forceDeduct ? 1 : 0), ("$o", ordId));
                }
            }

            // 3C. Tách dòng SL > 1 trên các Đơn lắp đặt / Thương mại ĐANG XỬ LÝ (chưa hoàn thành, chưa hủy) thành từng dòng SL = 1
            var pendingLines = new List<(long LineId, long OrderId, long Qty, long Price, long Cost, long Fee, long? LineSupId, long IsCustCost)>();
            using (var plq = Sql(c, $@"
                SELECT l.id, o.id, l.quantity, l.unit_price_vnd, l.unit_cost_snapshot_vnd, COALESCE(l.installer_fee_vnd,0),
                       {(hasLineSup ? "l.supplier_id" : "NULL")},
                       {(hasLineCustomCost ? "COALESCE(l.is_custom_cost,0)" : "0")}
                FROM v7_order_lines l
                JOIN v7_orders o ON o.id = l.order_id
                WHERE l.product_id = $p
                  AND l.quantity > 1
                  AND o.status NOT IN ('COMPLETED','CANCELLED')
                  {(hasOrdKind ? "AND COALESCE(o.order_kind,'INSTALL') IN ('INSTALL','COMMERCIAL')" : "")}
                  {(hasOrdDel ? "AND o.deleted_at IS NULL" : "")}
                  {(hasLineDel ? "AND l.deleted_at IS NULL" : "")}
                ORDER BY o.id ASC, l.id ASC", ("$p", productId)))
            using (var plr = plq.ExecuteReader())
            {
                while (plr.Read())
                {
                    pendingLines.Add((
                        plr.GetInt64(0), plr.GetInt64(1), plr.GetInt64(2), plr.GetInt64(3), plr.GetInt64(4), plr.GetInt64(5),
                        plr.IsDBNull(6) ? null : plr.GetInt64(6), plr.GetInt64(7)));
                }
            }
            foreach (var pl in pendingLines)
            {
                var baseFee = pl.Fee / pl.Qty;
                var firstFee = baseFee + (pl.Fee % pl.Qty);
                Execute(c, "UPDATE v7_order_lines SET quantity=1, installer_fee_vnd=$fee WHERE id=$lid", ("$fee", firstFee), ("$lid", pl.LineId));
                for (long i = 1; i < pl.Qty; i++)
                {
                    if (hasLineSup && hasLineCustomCost)
                    {
                        Execute(c, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,installer_fee_vnd,imei,plate_no,vin_no,supplier_id,is_custom_cost)
                            VALUES($o,$p,1,$price,$cost,$fee,NULL,'','',$sup,$custCost)",
                            ("$o", pl.OrderId), ("$p", productId), ("$price", pl.Price), ("$cost", pl.Cost), ("$fee", baseFee),
                            ("$sup", pl.LineSupId), ("$custCost", pl.IsCustCost));
                    }
                    else
                    {
                        Execute(c, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,installer_fee_vnd,imei,plate_no,vin_no)
                            VALUES($o,$p,1,$price,$cost,$fee,NULL,'','')",
                            ("$o", pl.OrderId), ("$p", productId), ("$price", pl.Price), ("$cost", pl.Cost), ("$fee", baseFee));
                    }
                }
            }

            // 3D. Chuyển đổi số dư tồn kho khả dụng dương còn lại trong kho thành các suất stock_units IN_STOCK (KHO-...)
            foreach (var (whId, remQty) in netWarehouseBalances)
            {
                if (remQty <= 0) continue;
                var effWh = whId > 0 ? whId : defaultWh;
                for (long i = 0; i < remQty; i++)
                {
                    var (supId, batchCost) = PopSupplierBatch();
                    var pImei = NextConvPlaceholderImei();
                    var uid = InsertConvertedStockUnit(pImei, supId, "IN_STOCK", warehouseId: effWh, customerId: null);
                    LogInventoryMovement("NKC", "RECEIVE", effWh, null, null, uid, batchCost, $"Chuyển đổi tồn kho sang quản lý IMEI [{sku}]");
                    convertedInStockUnits++;
                }
            }

            // 3E. Lưu trữ mềm (soft-archive) sổ quantity_movements cũ của sản phẩm để không cộng trùng tồn kho & công nợ NCC
            if (TableExists(c, "quantity_movements"))
            {
                if (!HasCol(c, "quantity_movements", "deleted_at"))
                    Execute(c, "ALTER TABLE quantity_movements ADD COLUMN deleted_at TEXT");
                if (!HasCol(c, "quantity_movements", "deleted_by"))
                    Execute(c, "ALTER TABLE quantity_movements ADD COLUMN deleted_by INTEGER");

                Execute(c, "UPDATE quantity_movements SET deleted_at=$now, deleted_by=$actor WHERE product_id=$p AND deleted_at IS NULL",
                    ("$now", nowIso), ("$actor", actor is > 0 ? actor : null), ("$p", productId));
            }

            if (TableExists(c, "audit_logs"))
            {
                Execute(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,'CONVERT_TO_IMEI','PRODUCT',$id,$d)",
                    ("$actor", actor is > 0 ? actor : null), ("$id", productId),
                    ("$d", $"Chuyển đổi [{sku}] sang quản lý theo IMEI: Tồn kho={convertedInStockUnits}, Đang ký gửi={convertedConsignedUnits}, Đơn hoàn thành chờ nhập IMEI={convertedInstalledUnits}"));
            }
        }
    }
}
