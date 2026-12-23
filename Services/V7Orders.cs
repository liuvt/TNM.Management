using Microsoft.Data.Sqlite;

namespace TNM.Management.Services;

public record V7OrderLineDraft(
    long ProductId,
    long Quantity,
    long? CustomUnitPrice = null,
    long? TargetActivationId = null,
    string? Imei = null,
    string? PlateNo = null,
    string? VinNo = null,
    long? CustomCostVnd = null,
    long? SupplierId = null,
    bool IsCustomCost = false,
    long? ReservedStockUnitId = null);

public record V7RenewalLineDraft(
    long ActivationId,
    long? CustomPriceVnd = null,
    string? CustomNewExpiry = null,
    string? NewPlateNo = null,
    string? NewOwnerName = null,
    string? NewOwnerPhone = null,
    long? CustomCostVnd = null,
    long? SupplierId = null,
    bool IsCustomCost = false);

public record V7OrderLineReport(long LineId, string Imei, string PlateNo = "", string VinNo = "");
public record V7OrderLineEdit(
    long LineId,
    long? UnitPriceOverride = null,
    string Imei = "",
    string PlateNo = "",
    string VinNo = "",
    long? CustomCostVnd = null,
    long? SupplierId = null,
    bool? IsCustomCost = null);
public record V7RenewalOrderLineUpdate(long LineId, string PrevExpiry, string NewExpiry, long UnitPriceVnd, string PlateNo = "", string VinNo = "", long? CustomCostVnd = null, long? SupplierId = null, bool? IsCustomCost = null);
public record V7ConsignmentConsumeDraft(long ConsignmentLineId, long Quantity = 1, string Imei = "", string PlateNo = "", string VinNo = "", long? CustomUnitPrice = null);
public record V7ConsignedStockChoice(
    long ConsignmentOrderId,
    string ConsignmentOrderCode,
    long ConsignmentLineId,
    long? StockUnitId,
    long ProductId,
    string ProductSku,
    string ProductName,
    bool IsSerialized,
    long AvailableQty,
    string Imei,
    long SuggestedUnitPrice,
    string HolderType,
    string HolderDisplay,
    long CustomerId,
    string CustomerName,
    long? InstallerEmployeeId,
    long? SupplierId);

public record V7OrderLine(
    long Id,
    long OrderId,
    long ProductId,
    string ProductSku,
    string ProductName,
    bool IsSerialized,
    long Quantity,
    long UnitPrice,
    long UnitCost,
    long InstallerFee,
    string? Imei,
    string PlateNo,
    string VinNo,
    long? ActivationId = null,
    long? RenewalId = null,
    string PrevExpiry = "",
    string NewExpiry = "",
    string DeviceNotes = "",
    long? StockUnitId = null,
    string ConsignmentLineStatus = "",
    long? ConsumedByOrderId = null,
    string ConsumedByOrderCode = "",
    string ReturnedAt = "",
    long? SupplierId = null,
    string SupplierName = "",
    bool IsCustomCost = false)
{
    public string ConsignmentLineStatusDisplay => ConsignmentLineStatus switch
    {
        "INSTALLED" => string.IsNullOrWhiteSpace(ConsumedByOrderCode) ? "Đã lắp đặt" : $"Đã lắp ({ConsumedByOrderCode})",
        "RETURNED" => "Đã trả về kho",
        "HELD" => "Đang ký gửi",
        _ => "Đang ký gửi"
    };
    public string ImeiAndPlateDisplay
    {
        get
        {
            var im = (Imei ?? "").Trim();
            var pl = (PlateNo ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(im) && !string.IsNullOrWhiteSpace(pl))
                return $"{im} · BS: {pl}";
            if (!string.IsNullOrWhiteSpace(im))
                return im;
            if (!string.IsNullOrWhiteSpace(pl))
                return IsSerialized ? $"Chưa nhập IMEI · BS: {pl}" : $"BS: {pl}";
            return IsSerialized ? "Chưa nhập IMEI" : "";
        }
    }
}

public record V7Order(
    long Id,
    string Code,
    string Customer,
    string CustomerPhone,
    string SaleSource,
    long ProductId,
    string Product,
    string Status,
    string Source,
    string? Imei,
    string? Warehouse,
    string? Installer,
    long? InstallerEmployeeId,
    long InstallerFee,
    string InstallAddress,
    string InstallAt,
    string PlateNo,
    long Price,
    List<V7OrderLine> Lines,
    string CustomerCode = "",
    string CustomerGroup = "",
    string RepresentativeName = "",
    string ContactName = "",
    long DurationMonths = 12,
    bool DeductStock = true,
    string ActivatedAt = "",
    long? WarehouseId = null,
    string Notes = "",
    bool Cod = false,
    long? SellerRecordId = null,
    long CostSnapshot = 0,
    bool NoInstallFee = false,
    long CustomerId = 0,
    bool IsAccountingLocked = false,
    string OrderKind = "INSTALL",
    string ConsignmentHolderType = "",
    long? ConsignmentSupplierId = null,
    long? ParentConsignmentOrderId = null,
    string ParentConsignmentOrderCode = "",
    bool RecordSupplierDebt = true)
{
    public string OrderKindDisplay => OrderKind switch
    {
        "CONSIGNMENT" => "Đơn ký gửi",
        "RENEWAL" => "Đơn gia hạn",
        "COMMERCIAL" => "Đơn thương mại",
        _ => "Đơn lắp đặt"
    };
    public long ConsignmentTotalQty => Lines.Sum(l => l.Quantity);
    public long ConsignmentInstalledQty => Lines.Where(l => l.ConsignmentLineStatus == "INSTALLED").Sum(l => l.Quantity);
    public long ConsignmentReturnedQty => Lines.Where(l => l.ConsignmentLineStatus == "RETURNED").Sum(l => l.Quantity);
    public long ConsignmentHeldQty => Lines.Where(l => string.IsNullOrWhiteSpace(l.ConsignmentLineStatus) || l.ConsignmentLineStatus == "HELD").Sum(l => l.Quantity);
    public string ConsignmentHolderDisplay => ConsignmentHolderType switch
    {
        "TECHNICIAN" => !string.IsNullOrWhiteSpace(Installer) ? $"Kỹ thuật: {Installer}" : "Kỹ thuật giữ",
        "SUPPLIER" => !string.IsNullOrWhiteSpace(Installer) ? $"NCC: {Installer}" : "Nhà cung cấp giữ",
        "PARTNER" => !string.IsNullOrWhiteSpace(Installer) ? $"Đối tác: {Installer}" : "Đối tác giữ",
        _ => !string.IsNullOrWhiteSpace(Installer) && Installer != "Ký gửi Đại lý / Khách hàng" ? Installer : $"ĐL/KH: {CustomerB2BDisplay}"
    };
    public string CustomerB2BDisplay => string.IsNullOrWhiteSpace(RepresentativeName) ? Customer : $"{Customer} (ĐD: {RepresentativeName})";
    public string DurationDisplay => DurationMonths == 12 ? "1 năm" : (DurationMonths > 0 && DurationMonths % 12 == 0) ? $"{DurationMonths / 12} năm" : $"{DurationMonths} tháng";
    public string InstallerTypeDisplay => OrderKind == "CONSIGNMENT" ? ConsignmentHolderDisplay : OrderKind == "RENEWAL" ? "Gia hạn dịch vụ" : OrderKind == "COMMERCIAL" ? (Source == "PARTNER" ? "NCC / Hãng đi lắp" : "Bán thương mại") : (Source == "PARTNER" ? "Hãng lắp đặt" : "ĐV lắp đặt");
    public string StockEffectDisplay => OrderKind == "CONSIGNMENT" ? $"Xuất ký gửi (Giữ {ConsignmentHeldQty}/{ConsignmentTotalQty})" : OrderKind == "RENEWAL" ? "Không xuất kho (Gia hạn)" : !string.IsNullOrWhiteSpace(ParentConsignmentOrderCode) ? $"Trừ từ Ký gửi ({ParentConsignmentOrderCode})" : (DeductStock ? "Trừ tồn kho" : (Source == "PARTNER" ? "Không trừ tồn kho (Hãng/NCC)" : "Không trừ tồn kho"));
    public string InstallPriceModeDisplay => OrderKind == "CONSIGNMENT" ? "Chưa tính công nợ (0 ₫)" : OrderKind == "RENEWAL" ? "Giá gia hạn" : (NoInstallFee || OrderKind == "COMMERCIAL" ? "Giá thương mại (Không công lắp)" : "Giá có lắp");
    public long GrossProfitSnapshot => Price - CostSnapshot - InstallerFee;
    public bool IsImmutable => Status == "COMPLETED";
    public bool HasMissingImei => OrderKind is not ("RENEWAL" or "CONSIGNMENT") && Lines.Any(l => l.IsSerialized && string.IsNullOrWhiteSpace(l.Imei));
    public int MissingImeiCount => OrderKind is "RENEWAL" or "CONSIGNMENT" ? 0 : Lines.Count(l => l.IsSerialized && string.IsNullOrWhiteSpace(l.Imei));
    public string CombinedImeiAndPlateDisplay
    {
        get
        {
            if (OrderKind == "CONSIGNMENT")
            {
                var installedLines = Lines
                    .Where(l => l.ConsignmentLineStatus == "INSTALLED" && (l.IsSerialized || !string.IsNullOrWhiteSpace(l.Imei) || !string.IsNullOrWhiteSpace(l.PlateNo)))
                    .ToList();
                if (installedLines.Count == 1)
                    return installedLines[0].ImeiAndPlateDisplay;
                if (installedLines.Count > 1)
                    return string.Join("\n", installedLines.Select((l, idx) => $"{idx + 1}. {l.ImeiAndPlateDisplay}"));
                return "";
            }

            var vehicleLines = Lines
                .Where(l => l.IsSerialized || !string.IsNullOrWhiteSpace(l.Imei) || !string.IsNullOrWhiteSpace(l.PlateNo))
                .ToList();
            if (vehicleLines.Count == 1)
                return vehicleLines[0].ImeiAndPlateDisplay;
            if (vehicleLines.Count > 1)
                return string.Join("\n", vehicleLines.Select((l, idx) => $"{idx + 1}. {l.ImeiAndPlateDisplay}"));

            var hdrImei = (Imei ?? "").Trim();
            if (hdrImei is "KHÔNG-IMEI") hdrImei = "";
            var hdrPlate = (PlateNo ?? "").Trim();
            if (hdrImei == "CHỜ-NHẬP-IMEI")
                return !string.IsNullOrWhiteSpace(hdrPlate) ? $"Chưa nhập IMEI · BS: {hdrPlate}" : "Chưa nhập IMEI";
            if (!string.IsNullOrWhiteSpace(hdrImei) && !string.IsNullOrWhiteSpace(hdrPlate))
                return $"{hdrImei} · BS: {hdrPlate}";
            if (!string.IsNullOrWhiteSpace(hdrImei))
                return hdrImei;
            if (!string.IsNullOrWhiteSpace(hdrPlate))
                return $"BS: {hdrPlate}";
            return "";
        }
    }
    public string ExportNotesDisplay
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Notes))
                parts.Add(Notes.Trim());
            foreach (var ln in Lines)
            {
                if (!string.IsNullOrWhiteSpace(ln.DeviceNotes))
                {
                    var dn = ln.DeviceNotes.Trim();
                    if (!parts.Any(p => p.Contains(dn, StringComparison.OrdinalIgnoreCase)))
                        parts.Add(Lines.Count > 1 && !string.IsNullOrWhiteSpace(ln.Imei) ? $"[{ln.Imei}] {dn}" : dn);
                }
            }
            return string.Join(" · ", parts);
        }
    }
    public string StatusDisplay => OrderKind == "CONSIGNMENT"
        ? Status switch
        {
            "CANCELLED" => "Đã hủy / Đã hoàn kho",
            "COMPLETED" => ConsignmentInstalledQty > 0
                ? $"Đã tất toán ký gửi (Lắp {ConsignmentInstalledQty}{(ConsignmentReturnedQty > 0 ? $" · Trả {ConsignmentReturnedQty}" : "")})"
                : $"Đã thu hồi hết về kho ({ConsignmentReturnedQty} SP)",
            _ => (ConsignmentInstalledQty > 0 || ConsignmentReturnedQty > 0)
                ? $"Đang ký gửi (Lắp {ConsignmentInstalledQty} · Trả {ConsignmentReturnedQty} · Giữ {ConsignmentHeldQty})"
                : $"Đang ký gửi ({ConsignmentHeldQty} SP)"
        }
        : Status switch
        {
            "PENDING" => OrderKind == "COMMERCIAL" ? "Chờ xuất hàng" : "Chờ điều phối",
            "APPROVED" => "Đã duyệt kho",
            "DISPATCHED" => OrderKind == "COMMERCIAL" ? "Đang giao hàng" : "Đang đi lắp đặt",
            "REPORTED" => "Đã báo IMEI",
            "COMPLETED" => HasMissingImei ? $"Đã hoàn thành (Chờ nhập {MissingImeiCount} IMEI)" : "Đã hoàn thành",
            "CANCELLED" => "Đã hủy",
            _ => Status
        };
}

public sealed class V7Orders(IWebHostEnvironment env)
{
    private readonly string path = Path.Combine(env.ContentRootPath, "App_Data", "tnm-local.db");
    private SqliteConnection Open() { var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, DefaultTimeout = 15 }.ToString()); c.Open(); AuditRuntime.Attach(c); return c; }
    private static SqliteCommand Cmd(SqliteConnection c, string sql, params (string, object?)[] p) { var q = c.CreateCommand(); q.CommandText = sql; foreach (var (k, v) in p) q.Parameters.AddWithValue(k, v ?? DBNull.Value); return q; }
    private static long Scalar(SqliteConnection c, string sql, params (string, object?)[] p) { using var q = Cmd(c, sql, p); return Convert.ToInt64(q.ExecuteScalar() ?? 0); }
    private static string Str(SqliteConnection c, string sql, params (string, object?)[] p) { using var q = Cmd(c, sql, p); return q.ExecuteScalar()?.ToString() ?? ""; }
    private static void Run(SqliteConnection c, string sql, params (string, object?)[] p) { using var q = Cmd(c, sql, p); q.ExecuteNonQuery(); }
    private T Tx<T>(long actor, Func<SqliteConnection, T> action) { using var scope = AuditRuntime.As(actor); return Tx(action); }
    private T Tx<T>(Func<SqliteConnection, T> action) { using var c = Open(); Run(c, "BEGIN IMMEDIATE"); try { var r = action(c); Run(c, "COMMIT"); DemoDb.NotifyNavCountsChanged(); return r; } catch { Run(c, "ROLLBACK"); throw; } }

    public void Initialize()
    {
        using var c = Open();
        Run(c, """
            CREATE TABLE IF NOT EXISTS v7_sellers(
              id INTEGER PRIMARY KEY,
              code TEXT NOT NULL UNIQUE,
              full_name TEXT NOT NULL,
              phone TEXT NOT NULL DEFAULT '',
              department TEXT NOT NULL DEFAULT 'Kinh doanh / Sale',
              order_commission_vnd INTEGER NOT NULL DEFAULT 0 CHECK(order_commission_vnd>=0),
              renewal_commission_vnd INTEGER NOT NULL DEFAULT 0 CHECK(renewal_commission_vnd>=0),
              notes TEXT NOT NULL DEFAULT '',
              is_active INTEGER NOT NULL DEFAULT 1 CHECK(is_active IN (0,1))
            );
            """);

        using var q = Cmd(c, "PRAGMA table_info(v7_orders)");
        using var r = q.ExecuteReader();
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (r.Read()) cols.Add(r.GetString(1));
        r.Close();
        if (!cols.Contains("installer_employee_id")) Run(c, "ALTER TABLE v7_orders ADD COLUMN installer_employee_id INTEGER REFERENCES employees(id)");
        if (!cols.Contains("installer_fee_vnd")) Run(c, "ALTER TABLE v7_orders ADD COLUMN installer_fee_vnd INTEGER NOT NULL DEFAULT 0");
        if (!cols.Contains("contact_name")) Run(c, "ALTER TABLE v7_orders ADD COLUMN contact_name TEXT NOT NULL DEFAULT ''");
        if (!cols.Contains("customer_phone")) Run(c, "ALTER TABLE v7_orders ADD COLUMN customer_phone TEXT NOT NULL DEFAULT ''");
        if (!cols.Contains("sale_source")) Run(c, "ALTER TABLE v7_orders ADD COLUMN sale_source TEXT NOT NULL DEFAULT ''");
        if (!cols.Contains("duration_months")) Run(c, "ALTER TABLE v7_orders ADD COLUMN duration_months INTEGER NOT NULL DEFAULT 12");
        if (!cols.Contains("deduct_stock")) Run(c, "ALTER TABLE v7_orders ADD COLUMN deduct_stock INTEGER NOT NULL DEFAULT 1");
        if (!cols.Contains("seller_record_id")) Run(c, "ALTER TABLE v7_orders ADD COLUMN seller_record_id INTEGER REFERENCES v7_sellers(id)");
        if (!cols.Contains("no_install_fee")) Run(c, "ALTER TABLE v7_orders ADD COLUMN no_install_fee INTEGER NOT NULL DEFAULT 0");
        if (!cols.Contains("order_kind")) Run(c, "ALTER TABLE v7_orders ADD COLUMN order_kind TEXT NOT NULL DEFAULT 'INSTALL'");
        if (!cols.Contains("consignment_holder_type")) Run(c, "ALTER TABLE v7_orders ADD COLUMN consignment_holder_type TEXT NOT NULL DEFAULT ''");
        if (!cols.Contains("consignment_supplier_id")) Run(c, "ALTER TABLE v7_orders ADD COLUMN consignment_supplier_id INTEGER REFERENCES suppliers(id)");
        if (!cols.Contains("parent_consignment_order_id")) Run(c, "ALTER TABLE v7_orders ADD COLUMN parent_consignment_order_id INTEGER REFERENCES v7_orders(id)");
        if (!cols.Contains("record_supplier_debt")) Run(c, "ALTER TABLE v7_orders ADD COLUMN record_supplier_debt INTEGER NOT NULL DEFAULT 1");

        using (var sq = Cmd(c, "PRAGMA table_info(stock_units)"))
        using (var sr = sq.ExecuteReader())
        {
            var suCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (sr.Read()) suCols.Add(sr.GetString(1));
            sr.Close();
            if (!suCols.Contains("consigned_order_id"))
                Run(c, "ALTER TABLE stock_units ADD COLUMN consigned_order_id INTEGER REFERENCES v7_orders(id)");
            if (!suCols.Contains("consigned_holder_type"))
                Run(c, "ALTER TABLE stock_units ADD COLUMN consigned_holder_type TEXT NOT NULL DEFAULT ''");
            if (!suCols.Contains("consigned_supplier_id"))
                Run(c, "ALTER TABLE stock_units ADD COLUMN consigned_supplier_id INTEGER REFERENCES suppliers(id)");
            if (!suCols.Contains("consigned_holder_name"))
                Run(c, "ALTER TABLE stock_units ADD COLUMN consigned_holder_name TEXT NOT NULL DEFAULT ''");
        }

        Run(c, """
            CREATE TABLE IF NOT EXISTS v7_order_lines(
              id INTEGER PRIMARY KEY,
              order_id INTEGER NOT NULL REFERENCES v7_orders(id) ON DELETE CASCADE,
              product_id INTEGER NOT NULL REFERENCES products(id),
              quantity INTEGER NOT NULL DEFAULT 1 CHECK(quantity>0),
              unit_price_vnd INTEGER NOT NULL DEFAULT 0 CHECK(unit_price_vnd>=0),
              unit_cost_snapshot_vnd INTEGER NOT NULL DEFAULT 0 CHECK(unit_cost_snapshot_vnd>=0),
              installer_fee_vnd INTEGER NOT NULL DEFAULT 0 CHECK(installer_fee_vnd>=0),
              imei TEXT,
              plate_no TEXT NOT NULL DEFAULT '',
              vin_no TEXT NOT NULL DEFAULT '',
              stock_unit_id INTEGER REFERENCES stock_units(id),
              activation_id INTEGER REFERENCES activations(id),
              renewal_id INTEGER REFERENCES renewals(id),
              prev_expiry TEXT NOT NULL DEFAULT '',
              new_expiry TEXT NOT NULL DEFAULT ''
            );
            CREATE INDEX IF NOT EXISTS ix_v7_order_lines_order ON v7_order_lines(order_id);
            """);

        using (var lq = Cmd(c, "PRAGMA table_info(v7_order_lines)"))
        using (var lr = lq.ExecuteReader())
        {
            var lineCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (lr.Read()) lineCols.Add(lr.GetString(1));
            lr.Close();
            if (!lineCols.Contains("stock_unit_id"))
                Run(c, "ALTER TABLE v7_order_lines ADD COLUMN stock_unit_id INTEGER REFERENCES stock_units(id)");
            if (!lineCols.Contains("activation_id"))
                Run(c, "ALTER TABLE v7_order_lines ADD COLUMN activation_id INTEGER REFERENCES activations(id)");
            if (!lineCols.Contains("renewal_id"))
                Run(c, "ALTER TABLE v7_order_lines ADD COLUMN renewal_id INTEGER REFERENCES renewals(id)");
            if (!lineCols.Contains("prev_expiry"))
                Run(c, "ALTER TABLE v7_order_lines ADD COLUMN prev_expiry TEXT NOT NULL DEFAULT ''");
            if (!lineCols.Contains("new_expiry"))
                Run(c, "ALTER TABLE v7_order_lines ADD COLUMN new_expiry TEXT NOT NULL DEFAULT ''");
            if (!lineCols.Contains("consignment_line_status"))
                Run(c, "ALTER TABLE v7_order_lines ADD COLUMN consignment_line_status TEXT NOT NULL DEFAULT ''");
            if (!lineCols.Contains("consumed_by_order_id"))
                Run(c, "ALTER TABLE v7_order_lines ADD COLUMN consumed_by_order_id INTEGER REFERENCES v7_orders(id)");
            if (!lineCols.Contains("returned_at"))
                Run(c, "ALTER TABLE v7_order_lines ADD COLUMN returned_at TEXT NOT NULL DEFAULT ''");
            if (!lineCols.Contains("returned_warehouse_id"))
                Run(c, "ALTER TABLE v7_order_lines ADD COLUMN returned_warehouse_id INTEGER REFERENCES warehouses(id)");
            if (!lineCols.Contains("supplier_id"))
                Run(c, "ALTER TABLE v7_order_lines ADD COLUMN supplier_id INTEGER REFERENCES suppliers(id)");
            if (!lineCols.Contains("is_custom_cost"))
                Run(c, "ALTER TABLE v7_order_lines ADD COLUMN is_custom_cost INTEGER NOT NULL DEFAULT 0");
        }
        GroupPriceResolver.EnsureRenewalSupplierSchema(c);

        Run(c, """
            INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,installer_fee_vnd,imei,plate_no,vin_no)
            SELECT o.id,o.product_id,o.quantity,o.unit_price_vnd,o.unit_cost_snapshot_vnd,COALESCE(o.installer_fee_vnd,0),o.imei,COALESCE(o.plate_no,''),COALESCE(o.vin_no,'')
            FROM v7_orders o
            WHERE NOT EXISTS (SELECT 1 FROM v7_order_lines l WHERE l.order_id=o.id);
            """);

        // Tạm gỡ trigger khóa đơn hoàn thành trước khi đồng bộ phân loại đơn cũ & ánh xạ lịch sử gia hạn thành Đơn gia hạn
        Run(c, """
            DROP TRIGGER IF EXISTS trg_v7_orders_lock_completed_update;
            DROP TRIGGER IF EXISTS trg_v7_order_lines_lock_completed_update;
            DROP TRIGGER IF EXISTS trg_v7_order_lines_lock_completed_insert;
            """);

        Run(c, @"UPDATE v7_orders
            SET order_kind = 'COMMERCIAL'
            WHERE COALESCE(order_kind,'INSTALL') = 'INSTALL'
              AND (COALESCE(no_install_fee,0) = 1 OR (source = 'PARTNER' AND COALESCE(installer_fee_vnd,0) = 0))");

        BackfillHistoricalRenewalsAsOrders(c);
        RepairCancelledAndDeletedOrdersStock(c);
        CleanPreFilledHeldConsignmentImeis(c);

        // Trigger khóa vĩnh viễn đơn hàng đã hoàn thành (COMPLETED) & giá snapshot cố định đối với user thường (cho phép Role Main điều chỉnh khi chưa chốt số, hoặc chuyển sang CANCELLED, hoặc luồng đồng bộ liên phân hệ hợp lệ)
        Run(c, """
            CREATE TRIGGER trg_v7_orders_lock_completed_update
            BEFORE UPDATE OF code, customer_id, seller_id, seller_record_id, product_id, quantity, unit_price_vnd, unit_cost_snapshot_vnd, source, status, warehouse_id, installer, installer_employee_id, installer_fee_vnd, no_install_fee, contact_name, customer_phone, sale_source, duration_months, deduct_stock, collect_on_delivery, install_address, install_at, notes, completed_at ON v7_orders
            WHEN OLD.status = 'COMPLETED' AND NEW.status <> 'CANCELLED'
              AND COALESCE(tnm_internal_sync(), 0) = 0
              AND LOWER(COALESCE((SELECT username FROM app_users WHERE id=NULLIF(tnm_actor(),0)),'')) <> 'vanlt_it'
            BEGIN
              SELECT RAISE(ABORT,'COMPLETED_ORDER_IMMUTABLE: Đơn hàng đã hoàn thành và khóa snapshot giá cố định, không thể thay đổi.');
            END;

            CREATE TRIGGER trg_v7_order_lines_lock_completed_update
            BEFORE UPDATE OF order_id, product_id, quantity, unit_price_vnd, unit_cost_snapshot_vnd, installer_fee_vnd ON v7_order_lines
            WHEN (SELECT status FROM v7_orders WHERE id = OLD.order_id) = 'COMPLETED'
              AND COALESCE(tnm_internal_sync(), 0) = 0
              AND LOWER(COALESCE((SELECT username FROM app_users WHERE id=NULLIF(tnm_actor(),0)),'')) <> 'vanlt_it'
            BEGIN
              SELECT RAISE(ABORT,'COMPLETED_ORDER_LINE_IMMUTABLE: Dòng sản phẩm của đơn hàng đã hoàn thành và khóa snapshot giá cố định, không thể thay đổi.');
            END;

            CREATE TRIGGER trg_v7_order_lines_lock_completed_insert
            BEFORE INSERT ON v7_order_lines
            WHEN (SELECT status FROM v7_orders WHERE id = NEW.order_id) = 'COMPLETED'
              AND COALESCE(tnm_internal_sync(), 0) = 0
              AND LOWER(COALESCE((SELECT username FROM app_users WHERE id=NULLIF(tnm_actor(),0)),'')) <> 'vanlt_it'
            BEGIN
              SELECT RAISE(ABORT,'COMPLETED_ORDER_LINE_IMMUTABLE: Đơn hàng đã hoàn thành, không thể thêm dòng sản phẩm mới.');
            END;

            DROP TRIGGER IF EXISTS trg_quantity_immutable_update;
            CREATE TRIGGER trg_quantity_immutable_update
            BEFORE UPDATE OF document_no, product_id, warehouse_id, location_id, delta_qty, movement_type, ref_type, ref_id, note, actor_user_id, occurred_at ON quantity_movements
            WHEN COALESCE(tnm_internal_sync(), 0) = 0
              AND LOWER(COALESCE((SELECT username FROM app_users WHERE id=NULLIF(tnm_actor(),0)),'')) <> 'vanlt_it'
            BEGIN
              SELECT RAISE(ABORT,'APPEND_ONLY_QUANTITY_LEDGER');
            END;

            DROP TRIGGER IF EXISTS trg_quantity_immutable_delete;
            CREATE TRIGGER trg_quantity_immutable_delete
            BEFORE DELETE ON quantity_movements
            WHEN LOWER(COALESCE((SELECT username FROM app_users WHERE id=NULLIF(tnm_actor(),0)),'')) <> 'vanlt_it'
            BEGIN
              SELECT RAISE(ABORT,'APPEND_ONLY_QUANTITY_LEDGER');
            END;
            """);

        if (cols.Contains("deleted_at"))
        {
            // Điều chỉnh tự động (idempotent) đơn SO7-000024 sang chế độ Không tính công lắp (Giá chưa lắp = 700,000đ thay vì Giá có lắp = 850,000đ)
            using (var fixQ = Cmd(c, "SELECT id, customer_id FROM v7_orders WHERE code='SO7-000024' AND deleted_at IS NULL AND status NOT IN ('COMPLETED','CANCELLED') AND COALESCE(no_install_fee,0)=0"))
            using (var fixR = fixQ.ExecuteReader())
            {
                if (fixR.Read())
                {
                    var so24Id = fixR.GetInt64(0);
                    var so24Cust = fixR.GetInt64(1);
                    fixR.Close();

                    var so24Lines = new List<(long LineId, long ProductId, long Qty)>();
                    using (var lq = Cmd(c, "SELECT id, product_id, quantity FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL", ("$o", so24Id)))
                    using (var lr = lq.ExecuteReader())
                    {
                        while (lr.Read())
                            so24Lines.Add((lr.GetInt64(0), lr.GetInt64(1), lr.GetInt64(2)));
                    }

                    long newTotal = 0;
                    foreach (var ln in so24Lines)
                    {
                        var (stdUnitPrice, _) = QuoteOrderPrice(c, so24Cust, ln.ProductId, includeInstallPrice: false);
                        Run(c, "UPDATE v7_order_lines SET unit_price_vnd=$p, installer_fee_vnd=0 WHERE id=$id", ("$p", stdUnitPrice), ("$id", ln.LineId));
                        newTotal += stdUnitPrice * ln.Qty;
                    }
                    if (so24Lines.Count > 0)
                    {
                        Run(c, "UPDATE v7_orders SET no_install_fee=1, unit_price_vnd=$total, installer_fee_vnd=0 WHERE id=$id", ("$total", newTotal), ("$id", so24Id));
                    }
                }
            }

            // Điều chỉnh tự động (idempotent) đơn hoàn thành SO7-000010 sang chế độ Không tính công lắp (Giá chưa lắp = 620,000đ x 20 = 12,400,000đ) & đồng bộ Hóa đơn SALE phía sau khi chưa chốt số
            var so10NeedFix = Scalar(c, @"SELECT COALESCE((SELECT id FROM v7_orders o
                WHERE o.code='SO7-000010' AND o.deleted_at IS NULL AND o.status='COMPLETED' AND COALESCE(o.no_install_fee,0)=0
                  AND NOT EXISTS (SELECT 1 FROM invoices iv WHERE iv.v7_order_id=o.id AND iv.deleted_at IS NULL AND COALESCE(iv.is_locked,0)=1)
                LIMIT 1), 0)");
            if (so10NeedFix > 0)
            {
                var mainActorId = Scalar(c, "SELECT COALESCE((SELECT id FROM app_users WHERE is_active=1 AND LOWER(username)='vanlt_it' LIMIT 1), 0)");
                if (mainActorId > 0)
                {
                    long cId = 0, dur = 12;
                    long? whId = null, empId = null, sellerRecId = null;
                    bool cod = false, deduct = true, partner = false;
                    string contact = "", phone = "", addr = "", instAt = "", notes = "", installerName = "", saleSrc = "", actAt = "";
                    using (var o10Q = Cmd(c, @"SELECT customer_id, COALESCE(contact_name,''), COALESCE(customer_phone,''), COALESCE(install_address,''),
                        COALESCE(install_at,''), COALESCE(duration_months,12), COALESCE(notes,''), COALESCE(collect_on_delivery,0),
                        warehouse_id, source, COALESCE(installer,''), installer_employee_id, COALESCE(deduct_stock,1),
                        seller_record_id, COALESCE(sale_source,''), COALESCE(activated_at,'')
                        FROM v7_orders WHERE id=$id", ("$id", so10NeedFix)))
                    using (var o10R = o10Q.ExecuteReader())
                    {
                        if (o10R.Read())
                        {
                            cId = o10R.GetInt64(0);
                            contact = o10R.GetString(1);
                            phone = o10R.GetString(2);
                            addr = o10R.GetString(3);
                            instAt = o10R.GetString(4);
                            dur = o10R.GetInt64(5);
                            notes = o10R.GetString(6);
                            cod = o10R.GetInt64(7) == 1;
                            whId = o10R.IsDBNull(8) ? null : o10R.GetInt64(8);
                            partner = o10R.GetString(9) == "PARTNER";
                            installerName = o10R.GetString(10);
                            empId = o10R.IsDBNull(11) ? null : o10R.GetInt64(11);
                            deduct = o10R.GetInt64(12) == 1;
                            sellerRecId = o10R.IsDBNull(13) ? null : o10R.GetInt64(13);
                            saleSrc = o10R.GetString(14);
                            actAt = o10R.GetString(15);
                        }
                    }
                    c.Close();
                    UpdateCompletedOrderMain(
                        mainActorId, so10NeedFix, cId, contact, phone, addr, instAt, dur, notes, cod,
                        whId, partner, installerName, empId, deduct, noInstallFee: true, sellerRecId, saleSrc, actAt, null);
                    return;
                }
            }
        }
    }

    private void BackfillHistoricalRenewalsAsOrders(SqliteConnection c)
    {
        var renCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var rq = Cmd(c, "PRAGMA table_info(renewals)"))
        using (var rr = rq.ExecuteReader())
        {
            while (rr.Read()) renCols.Add(rr.GetString(1));
        }
        if (!renCols.Contains("v7_order_id")) return;

        var renDelFilter = renCols.Contains("deleted_at") ? "AND r.deleted_at IS NULL" : "";
        var actCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var aq = Cmd(c, "PRAGMA table_info(activations)"))
        using (var ar = aq.ExecuteReader())
        {
            while (ar.Read()) actCols.Add(ar.GetString(1));
        }
        var actDelFilter = actCols.Contains("deleted_at") ? "AND a.deleted_at IS NULL" : "";
        var hasOwnerCols = actCols.Contains("owner_name") && actCols.Contains("owner_phone");

        var defaultActorId = Scalar(c, "SELECT COALESCE((SELECT id FROM app_users WHERE LOWER(username)='vanlt_it' LIMIT 1), (SELECT id FROM app_users ORDER BY id LIMIT 1), 0)");
        if (defaultActorId <= 0) return;

        var unlinked = new List<(long RenId, long ActId, long CustId, long ProdId, long StockUnitId, long? SellerId, string SellerName, string SrcType, int DurMonths, string RenAt, string PrevExp, string NewExp, long Amt, string PayMethod, string Imei, string Plate, string Vin, string OwnerName, string OwnerPhone)>();
        var ownerSelect = hasOwnerCols ? "COALESCE(a.owner_name,''), COALESCE(a.owner_phone,'')" : "'', ''";
        using (var q = Cmd(c, $@"
            SELECT r.id, r.activation_id, COALESCE(r.customer_id, a.customer_id), a.product_id, a.stock_unit_id,
                   r.seller_id, COALESCE(r.seller_name,''), r.source_type, COALESCE(r.duration_months, 12),
                   r.renewed_at, r.previous_expiry, r.new_expiry, r.amount_vnd, r.payment_method,
                   u.imei, COALESCE(a.plate_no,''), COALESCE(a.vin_no,''), {ownerSelect}
            FROM renewals r
            JOIN activations a ON a.id = r.activation_id
            JOIN stock_units u ON u.id = a.stock_unit_id
            WHERE r.v7_order_id IS NULL {renDelFilter} {actDelFilter}
            ORDER BY r.id ASC"))
        using (var r = q.ExecuteReader())
        {
            while (r.Read())
            {
                unlinked.Add((
                    r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4),
                    r.IsDBNull(5) ? null : r.GetInt64(5), r.GetString(6), r.GetString(7), r.GetInt32(8),
                    r.GetString(9), r.GetString(10), r.GetString(11), r.GetInt64(12), r.GetString(13),
                    r.GetString(14), r.GetString(15), r.GetString(16), r.GetString(17), r.GetString(18)));
            }
        }
        if (unlinked.Count == 0) return;

        using var scope = AuditRuntime.As(defaultActorId);
        foreach (var item in unlinked)
        {
            DateTime? renDt = DateTime.TryParse(item.RenAt, out var parsed) ? parsed : null;
            DateTime? prevDt = DateTime.TryParse(item.PrevExp, out var pp) ? pp : null;
            DateTime? nextDt = DateTime.TryParse(item.NewExp, out var np) ? np : null;
            var estCost = GroupPriceResolver.ResolveRenewalCostForDuration(c, null, item.CustId, item.ProdId, item.DurMonths, prevDt, nextDt, renDt);

            Run(c, @"INSERT INTO v7_orders(code,order_kind,customer_id,seller_id,seller_record_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,source,status,installer,installer_fee_vnd,no_install_fee,contact_name,customer_phone,sale_source,duration_months,deduct_stock,collect_on_delivery,plate_no,vin_no,notes,imei,activated_at,completed_at)
                VALUES($tmpCode,'RENEWAL',$c,$actor,$sellerRec,$p,1,$price,$cost,'INTERNAL','COMPLETED','Gia hạn dịch vụ',0,1,$contact,$phone,$src,$dur,0,$cod,$plate,$vin,$note,$imei,$act,$comp)",
                ("$tmpCode", "TMP-GH-" + Guid.NewGuid().ToString("N")[..12]),
                ("$c", item.CustId),
                ("$actor", defaultActorId),
                ("$sellerRec", item.SellerId),
                ("$p", item.ProdId),
                ("$price", item.Amt),
                ("$cost", estCost),
                ("$contact", item.OwnerName),
                ("$phone", item.OwnerPhone),
                ("$src", item.SellerName),
                ("$dur", item.DurMonths > 0 ? item.DurMonths : 12),
                ("$cod", item.PayMethod == "CASH" ? 1 : 0),
                ("$plate", item.Plate),
                ("$vin", item.Vin),
                ("$note", $"Đơn gia hạn ({item.SrcType}): {item.PrevExp} → {item.NewExp}"),
                ("$imei", item.Imei),
                ("$act", item.RenAt),
                ("$comp", item.RenAt.Length <= 10 ? item.RenAt + " 12:00:00" : item.RenAt));
            var newOrdId = Scalar(c, "SELECT last_insert_rowid()");
            Run(c, "UPDATE v7_orders SET code=$code WHERE id=$id", ("$code", $"GH7-{newOrdId:000000}"), ("$id", newOrdId));

            Run(c, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,installer_fee_vnd,imei,plate_no,vin_no,stock_unit_id,activation_id,renewal_id,prev_expiry,new_expiry)
                VALUES($o,$p,1,$price,$cost,0,$imei,$plate,$vin,$sid,$aid,$rid,$prev,$next)",
                ("$o", newOrdId), ("$p", item.ProdId), ("$price", item.Amt), ("$cost", estCost),
                ("$imei", item.Imei), ("$plate", item.Plate), ("$vin", item.Vin),
                ("$sid", item.StockUnitId), ("$aid", item.ActId), ("$rid", item.RenId),
                ("$prev", item.PrevExp), ("$next", item.NewExp));

            Run(c, "UPDATE renewals SET v7_order_id=$o WHERE id=$r", ("$o", newOrdId), ("$r", item.RenId));
            Run(c, "UPDATE invoices SET v7_order_id=$o WHERE renewal_id=$r AND v7_order_id IS NULL", ("$o", newOrdId), ("$r", item.RenId));
        }
    }

    private static bool HasCol(SqliteConnection c, string table, string col)
    {
        using var q = Cmd(c, $"PRAGMA table_info({table})");
        using var r = q.ExecuteReader();
        while (r.Read())
        {
            if (string.Equals(r.GetString(1), col, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void UpsertStockEffect(SqliteConnection c, long orderId, long stockUnitId)
    {
        if (stockUnitId <= 0) return;
        var existingId = Scalar(c, "SELECT COALESCE((SELECT id FROM v7_stock_effects WHERE stock_unit_id=$s LIMIT 1), 0)", ("$s", stockUnitId));
        if (existingId > 0)
        {
            if (HasCol(c, "v7_stock_effects", "deleted_at"))
                Run(c, "UPDATE v7_stock_effects SET order_id=$o, deleted_at=NULL, deleted_by=NULL WHERE id=$id", ("$o", orderId), ("$id", existingId));
            else
                Run(c, "UPDATE v7_stock_effects SET order_id=$o WHERE id=$id", ("$o", orderId), ("$id", existingId));
        }
        else
        {
            Run(c, "INSERT INTO v7_stock_effects(order_id,stock_unit_id) VALUES($o,$s)", ("$o", orderId), ("$s", stockUnitId));
        }
    }

    private static void DetachStockEffectToArchive(SqliteConnection c, long stockUnitId, long? actor)
    {
        if (stockUnitId <= 0) return;
        var effId = Scalar(c, "SELECT COALESCE((SELECT id FROM v7_stock_effects WHERE stock_unit_id=$s LIMIT 1), 0)", ("$s", stockUnitId));
        if (effId <= 0) return;

        using var uq = Cmd(c, "SELECT product_id, imei, customer_id FROM stock_units WHERE id=$s", ("$s", stockUnitId));
        using var ur = uq.ExecuteReader();
        if (!ur.Read()) return;
        var prodId = ur.GetInt64(0);
        var imei = ur.GetString(1);
        long? custId = ur.IsDBNull(2) ? null : ur.GetInt64(2);
        ur.Close();

        var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var archiveImei = $"{imei}#EFFDEL#{effId}_{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
        if (HasCol(c, "stock_units", "deleted_at"))
        {
            Run(c, @"INSERT INTO stock_units(product_id,imei,status,warehouse_id,customer_id,employee_id,created_at,updated_at,deleted_at,deleted_by)
                VALUES($p,$imei,'INSTALLED',NULL,$c,NULL,datetime('now'),datetime('now'),$now,$actor)",
                ("$p", prodId), ("$imei", archiveImei), ("$c", custId), ("$now", nowIso), ("$actor", actor is > 0 ? actor : null));
        }
        else
        {
            Run(c, "INSERT INTO stock_units(product_id,imei,status,warehouse_id,customer_id,employee_id) VALUES($p,$imei,'INSTALLED',NULL,$c,NULL)",
                ("$p", prodId), ("$imei", archiveImei), ("$c", custId));
        }
        var archId = Scalar(c, "SELECT last_insert_rowid()");
        if (HasCol(c, "v7_stock_effects", "deleted_at"))
        {
            Run(c, "UPDATE v7_stock_effects SET stock_unit_id=$arch, deleted_at=COALESCE(deleted_at,$now), deleted_by=COALESCE(deleted_by,$actor) WHERE id=$id",
                ("$arch", archId), ("$now", nowIso), ("$actor", actor is > 0 ? actor : null), ("$id", effId));
        }
        else
        {
            Run(c, "UPDATE v7_stock_effects SET stock_unit_id=$arch WHERE id=$id", ("$arch", archId), ("$id", effId));
        }
    }

    /// <summary>
    /// Kiểm tra trùng số IMEI chuẩn xác:
    /// - BỎ QUA hoàn toàn đơn CANCELLED, đơn/dòng đã xóa mềm (deleted_at IS NOT NULL) và thiết bị đã xóa mềm.
    /// - Chỉ báo trùng khi: (1) IMEI đang kích hoạt thực tế trên xe ở bảng Thiết bị, hoặc (2) IMEI đang nằm trên 1 đơn đang xử lý khác chưa hủy.
    /// </summary>
    private static void ValidateImeiNotActiveOrPendingOnOtherOrder(SqliteConnection c, string? rawImei, long excludeOrderId)
    {
        var clean = (rawImei ?? "").Trim();
        if (string.IsNullOrWhiteSpace(clean)) return;

        var actDelCond = HasCol(c, "activations", "deleted_at") ? "AND a.deleted_at IS NULL" : "";
        var suDelCond = HasCol(c, "stock_units", "deleted_at") ? "AND u.deleted_at IS NULL" : "";
        var ordDelCond = HasCol(c, "v7_orders", "deleted_at") ? "AND o.deleted_at IS NULL" : "";
        var lineDelCond = HasCol(c, "v7_order_lines", "deleted_at") ? "AND l.deleted_at IS NULL" : "";

        // 1. Đã kích hoạt thực tế trên bảng Thiết bị (không tính xe khai báo sẵn chưa gắn IMEI hoặc đơn đã hủy/xóa)
        using (var aq = Cmd(c, $@"
            SELECT a.id, COALESCE(a.plate_no,''), COALESCE(cu.name,''), COALESCE(o.code,''), COALESCE(o.id,0)
            FROM activations a
            JOIN stock_units u ON u.id = a.stock_unit_id
            LEFT JOIN customers cu ON cu.id = a.customer_id
            LEFT JOIN v7_orders o ON o.id = a.v7_order_id
            WHERE UPPER(TRIM(u.imei)) = UPPER($imei)
              AND COALESCE(a.is_pre_declared, 0) = 0
              {actDelCond} {suDelCond}
              AND (a.v7_order_id IS NULL OR (o.status <> 'CANCELLED' {(HasCol(c, "v7_orders", "deleted_at") ? "AND o.deleted_at IS NULL" : "")}))
            LIMIT 1", ("$imei", clean)))
        using (var ar = aq.ExecuteReader())
        {
            if (ar.Read())
            {
                var ordId = ar.GetInt64(4);
                if (ordId != excludeOrderId)
                {
                    var plate = ar.GetString(1);
                    var cust = ar.GetString(2);
                    var ordCode = ar.GetString(3);
                    var plateInfo = string.IsNullOrWhiteSpace(plate) ? "" : $" (Biển số: {plate})";
                    var ordInfo = string.IsNullOrWhiteSpace(ordCode) ? "" : $" thuộc đơn {ordCode}";
                    throw new InvalidOperationException($"Mã IMEI '{clean}' đã được kích hoạt sử dụng cho [{cust}]{plateInfo}{ordInfo}.");
                }
            }
        }

        // 2. Đang được nhập chờ hoàn thành trên một đơn hàng đang xử lý khác (chưa hủy, chưa xóa mềm)
        using (var pq = Cmd(c, $@"
            SELECT o.code, COALESCE(cu.name,''), o.status
            FROM v7_order_lines l
            JOIN v7_orders o ON o.id = l.order_id
            LEFT JOIN customers cu ON cu.id = o.customer_id
            WHERE l.order_id <> $excl
              AND UPPER(TRIM(COALESCE(l.imei,''))) = UPPER($imei)
              AND o.status NOT IN ('CANCELLED', 'COMPLETED')
              AND COALESCE(o.order_kind, 'INSTALL') NOT IN ('RENEWAL', 'CONSIGNMENT')
              {ordDelCond} {lineDelCond}
            ORDER BY o.id DESC LIMIT 1", ("$excl", excludeOrderId), ("$imei", clean)))
        using (var pr = pq.ExecuteReader())
        {
            if (pr.Read())
            {
                var otherCode = pr.GetString(0);
                var otherCust = pr.GetString(1);
                throw new InvalidOperationException($"Mã IMEI '{clean}' đang được gắn chờ xử lý trên đơn hàng {otherCode} ({otherCust}). Vui lòng kiểm tra, gỡ IMEI hoặc hủy đơn {otherCode} trước.");
            }
        }
    }

    /// <summary>
    /// Nếu một stock_unit có IMEI thật trong kho đang bị một đơn 'CHỜ-NHẬP-IMEI' (l.imei IS NULL) giữ chỗ tạm để trừ số lượng tồn kho
    /// (chưa hề có bản ghi kích hoạt activations), tự động chuyển slot trừ kho tạm của đơn kia sang một dòng IN_STOCK rảnh khác,
    /// trả mã IMEI thật này về lại trạng thái IN_STOCK tại kho để đơn hiện tại sử dụng bình thường.
    /// </summary>
    private static bool ReclaimAnonymouslyHeldStockUnitIfNeeded(SqliteConnection c, long stockUnitId, long preferredWh, long? actor = null, IReadOnlySet<string>? excludeImeis = null, long keepConsignmentOrderId = 0)
    {
        if (stockUnitId <= 0) return false;
        var suDelCond = HasCol(c, "stock_units", "deleted_at") ? "AND deleted_at IS NULL" : "";
        var actDelCond = HasCol(c, "activations", "deleted_at") ? "AND deleted_at IS NULL" : "";
        var ordDelCond = HasCol(c, "v7_orders", "deleted_at") ? "AND o.deleted_at IS NULL" : "";
        var lineDelCond = HasCol(c, "v7_order_lines", "deleted_at") ? "AND l.deleted_at IS NULL" : "";
        var tlDelCond = HasCol(c, "inventory_transaction_lines", "deleted_at") ? "AND deleted_at IS NULL" : "";

        var curStatus = Str(c, $"SELECT COALESCE((SELECT status FROM stock_units WHERE id=$id {suDelCond}), '')", ("$id", stockUnitId));
        if (curStatus == "IN_STOCK") return true;

        var defaultWh = preferredWh > 0
            ? preferredWh
            : Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");

        if (curStatus is "CONSIGNED" or "TECHNICIAN")
        {
            long kgLineId = 0, kgOrderId = 0, kgWh = defaultWh, kgUnitProdId = 0;
            using (var kq = Cmd(c, $@"
                SELECT l.id, l.order_id, COALESCE(o.warehouse_id, $w), u.product_id
                FROM v7_order_lines l
                JOIN v7_orders o ON o.id = l.order_id
                JOIN stock_units u ON u.id = l.stock_unit_id
                WHERE l.stock_unit_id = $s
                  AND o.order_kind = 'CONSIGNMENT'
                  AND o.status <> 'CANCELLED'
                  AND ($keepKg <= 0 OR o.id <> $keepKg)
                  AND COALESCE(l.consignment_line_status, 'HELD') IN ('', 'HELD')
                  AND (l.imei IS NULL OR TRIM(l.imei) = '' OR UPPER(TRIM(l.imei)) LIKE 'KHO-%')
                  {ordDelCond} {lineDelCond}
                ORDER BY l.id DESC LIMIT 1", ("$s", stockUnitId), ("$w", defaultWh), ("$keepKg", keepConsignmentOrderId)))
            using (var kr = kq.ExecuteReader())
            {
                if (kr.Read())
                {
                    kgLineId = kr.GetInt64(0);
                    kgOrderId = kr.GetInt64(1);
                    kgWh = kr.GetInt64(2) > 0 ? kr.GetInt64(2) : defaultWh;
                    kgUnitProdId = kr.GetInt64(3);
                }
            }

            if (kgLineId > 0)
            {
                long repKgId = 0;
                using (var rq = Cmd(c, $@"
                    SELECT u2.id, u2.imei FROM stock_units u2
                    WHERE u2.product_id = $p
                      AND u2.id <> $sid
                      AND u2.status = 'IN_STOCK'
                      {(HasCol(c, "stock_units", "deleted_at") ? "AND u2.deleted_at IS NULL" : "")}
                      AND NOT EXISTS (
                          SELECT 1 FROM v7_order_lines lp
                          JOIN v7_orders op ON op.id = lp.order_id
                          WHERE UPPER(TRIM(COALESCE(lp.imei,''))) = UPPER(TRIM(u2.imei))
                            AND op.status NOT IN ('COMPLETED','CANCELLED')
                            {(HasCol(c, "v7_orders", "deleted_at") ? "AND op.deleted_at IS NULL" : "")}
                            {(HasCol(c, "v7_order_lines", "deleted_at") ? "AND lp.deleted_at IS NULL" : "")}
                      )
                    ORDER BY CASE WHEN u2.warehouse_id = $w THEN 0 ELSE 1 END,
                             CASE WHEN u2.imei LIKE 'KHO-%' THEN 0 ELSE 1 END,
                             u2.id DESC", ("$p", kgUnitProdId), ("$sid", stockUnitId), ("$w", kgWh)))
                using (var rr = rq.ExecuteReader())
                {
                    while (rr.Read())
                    {
                        var candId = rr.GetInt64(0);
                        var candImei = rr.GetString(1).Trim();
                        if (excludeImeis is not null && excludeImeis.Contains(candImei))
                            continue;
                        repKgId = candId;
                        break;
                    }
                }

                if (repKgId > 0)
                {
                    var repWh = Scalar(c, "SELECT COALESCE(warehouse_id, $w) FROM stock_units WHERE id=$id", ("$w", kgWh), ("$id", repKgId));
                    using var hq = Cmd(c, "SELECT status, customer_id, employee_id, consigned_order_id, COALESCE(consigned_holder_type,''), consigned_supplier_id, COALESCE(consigned_holder_name,'') FROM stock_units WHERE id=$id", ("$id", stockUnitId));
                    using var hr = hq.ExecuteReader();
                    if (hr.Read())
                    {
                        var hSt = hr.GetString(0);
                        object hCust = hr.IsDBNull(1) ? DBNull.Value : hr.GetInt64(1);
                        object hEmp = hr.IsDBNull(2) ? DBNull.Value : hr.GetInt64(2);
                        object hOrd = hr.IsDBNull(3) ? kgOrderId : hr.GetInt64(3);
                        var hType = hr.GetString(4);
                        object hSup = hr.IsDBNull(5) ? DBNull.Value : hr.GetInt64(5);
                        var hName = hr.GetString(6);
                        hr.Close();

                        Run(c, @"UPDATE stock_units
                            SET status=$st, warehouse_id=NULL, customer_id=$cust, employee_id=$emp,
                                consigned_order_id=$ord, consigned_holder_type=$ht, consigned_supplier_id=$sup, consigned_holder_name=$hn,
                                updated_at=CURRENT_TIMESTAMP
                            WHERE id=$rep",
                            ("$st", hSt), ("$cust", hCust), ("$emp", hEmp), ("$ord", hOrd), ("$ht", hType), ("$sup", hSup), ("$hn", hName), ("$rep", repKgId));
                        using (AuditRuntime.AllowCompletedOrderSync())
                        {
                            Run(c, "UPDATE v7_order_lines SET stock_unit_id=$rep, imei=NULL WHERE id=$lid", ("$rep", repKgId), ("$lid", kgLineId));
                        }
                        Run(c, $@"UPDATE inventory_transaction_lines SET stock_unit_id=$rep
                            WHERE stock_unit_id=$sid {tlDelCond}
                              AND transaction_id IN (SELECT id FROM inventory_transactions WHERE movement_type IN ('CONSIGN_OUT','TECH_OUT'))
                              AND NOT EXISTS (SELECT 1 FROM inventory_transaction_lines x WHERE x.transaction_id=inventory_transaction_lines.transaction_id AND x.stock_unit_id=$rep)",
                            ("$rep", repKgId), ("$sid", stockUnitId));
                        Run(c, @"UPDATE stock_units
                            SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL,
                                consigned_order_id=NULL, consigned_holder_type='', consigned_supplier_id=NULL, consigned_holder_name='',
                                updated_at=CURRENT_TIMESTAMP
                            WHERE id=$sid",
                            ("$w", repWh > 0 ? repWh : kgWh), ("$sid", stockUnitId));
                        return true;
                    }
                }
            }
            return true;
        }

        if (curStatus != "INSTALLED") return false;

        // Nếu đã có kích hoạt thực tế trên bảng Thiết bị thì KHÔNG được giải phóng
        if (Scalar(c, $"SELECT COUNT(*) FROM activations WHERE stock_unit_id=$s AND COALESCE(is_pre_declared,0)=0 {actDelCond}", ("$s", stockUnitId)) > 0)
            return false;

        // Kiểm tra xem stock_unit này có đang bị giữ bởi dòng đơn 'CHỜ-NHẬP-IMEI' (l.imei IS NULL) hay không
        long anonLineId = 0, anonOrderId = 0, anonCustId = 0, anonWh = defaultWh, unitProdId = 0;
        using (var lq = Cmd(c, $@"
            SELECT l.id, l.order_id, o.customer_id, COALESCE(o.warehouse_id, $w), u.product_id
            FROM v7_order_lines l
            JOIN v7_orders o ON o.id = l.order_id
            JOIN stock_units u ON u.id = l.stock_unit_id
            WHERE l.stock_unit_id = $s
              AND o.status = 'COMPLETED'
              AND (l.imei IS NULL OR TRIM(l.imei) = '')
              {ordDelCond} {lineDelCond}
            ORDER BY l.id DESC LIMIT 1", ("$s", stockUnitId), ("$w", defaultWh)))
        using (var lr = lq.ExecuteReader())
        {
            if (lr.Read())
            {
                anonLineId = lr.GetInt64(0);
                anonOrderId = lr.GetInt64(1);
                anonCustId = lr.GetInt64(2);
                anonWh = lr.GetInt64(3) > 0 ? lr.GetInt64(3) : defaultWh;
                unitProdId = lr.GetInt64(4);
            }
        }

        if (anonLineId > 0)
        {
            // Tìm 1 thiết bị IN_STOCK khác cùng product_id chưa bị gõ trên bất kỳ đơn chờ xử lý nào (và không nằm trong danh sách excludeImeis) để thế chỗ slot trừ kho tạm
            long replacementId = 0;
            using (var rq = Cmd(c, $@"
                SELECT u2.id, u2.imei FROM stock_units u2
                WHERE u2.product_id = $p
                  AND u2.id <> $sid
                  AND u2.status = 'IN_STOCK'
                  {(HasCol(c, "stock_units", "deleted_at") ? "AND u2.deleted_at IS NULL" : "")}
                  AND NOT EXISTS (
                      SELECT 1 FROM v7_order_lines lp
                      JOIN v7_orders op ON op.id = lp.order_id
                      WHERE UPPER(TRIM(COALESCE(lp.imei,''))) = UPPER(TRIM(u2.imei))
                        AND op.status <> 'COMPLETED'
                        {(HasCol(c, "v7_orders", "deleted_at") ? "AND op.deleted_at IS NULL" : "")}
                        {(HasCol(c, "v7_order_lines", "deleted_at") ? "AND lp.deleted_at IS NULL" : "")}
                  )
                ORDER BY CASE WHEN u2.warehouse_id = $w THEN 0 ELSE 1 END,
                         CASE WHEN u2.imei LIKE 'KHO-%' THEN 0 ELSE 1 END,
                         u2.id DESC", ("$p", unitProdId), ("$sid", stockUnitId), ("$w", anonWh)))
            using (var rr = rq.ExecuteReader())
            {
                while (rr.Read())
                {
                    var candId = rr.GetInt64(0);
                    var candImei = rr.GetString(1).Trim();
                    if (excludeImeis is not null && excludeImeis.Contains(candImei))
                        continue;
                    replacementId = candId;
                    break;
                }
            }

            if (replacementId <= 0)
                return false;

            if (Scalar(c, "SELECT COUNT(*) FROM v7_stock_effects WHERE stock_unit_id=$rep", ("$rep", replacementId)) > 0)
            {
                DetachStockEffectToArchive(c, replacementId, actor);
            }

            Run(c, "UPDATE stock_units SET status='INSTALLED', warehouse_id=NULL, customer_id=$c, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$rep",
                ("$c", anonCustId), ("$rep", replacementId));
            Run(c, "UPDATE v7_order_lines SET stock_unit_id=$rep WHERE id=$lid",
                ("$rep", replacementId), ("$lid", anonLineId));
            Run(c, "UPDATE v7_stock_effects SET stock_unit_id=$rep WHERE stock_unit_id=$sid",
                ("$rep", replacementId), ("$sid", stockUnitId));
            Run(c, $@"UPDATE inventory_transaction_lines SET stock_unit_id=$rep
                WHERE stock_unit_id=$sid {tlDelCond}
                  AND transaction_id IN (SELECT id FROM inventory_transactions WHERE movement_type='SALE_OUT')
                  AND NOT EXISTS (SELECT 1 FROM inventory_transaction_lines x WHERE x.transaction_id=inventory_transaction_lines.transaction_id AND x.stock_unit_id=$rep)",
                ("$rep", replacementId), ("$sid", stockUnitId));
            Run(c, "UPDATE stock_units SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                ("$w", anonWh), ("$sid", stockUnitId));
            return true;
        }

        // Trường hợp mồ côi: status='INSTALLED', không có activations và cũng không gắn với đơn COMPLETED nào đang hoạt động -> hoàn về IN_STOCK
        var activeCompletedHold = Scalar(c, $@"
            SELECT COUNT(*) FROM v7_order_lines l
            JOIN v7_orders o ON o.id = l.order_id
            WHERE (l.stock_unit_id = $s OR UPPER(TRIM(COALESCE(l.imei,''))) = UPPER((SELECT imei FROM stock_units WHERE id=$s)))
              AND o.status = 'COMPLETED'
              {ordDelCond} {lineDelCond}", ("$s", stockUnitId));

        if (activeCompletedHold == 0)
        {
            DetachStockEffectToArchive(c, stockUnitId, actor);
            Run(c, "UPDATE stock_units SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                ("$w", defaultWh), ("$sid", stockUnitId));
            return true;
        }

        return false;
    }

    /// <summary>
    /// Chạy idempotent lúc khởi động:
    /// 1) Đối với mọi đơn hàng đã HỦY (CANCELLED) hoặc đã XÓA MỀM (deleted_at IS NOT NULL) mà vẫn còn lưu IMEI / giữ thiết bị (VD: SO7-000019 gồm 10 IMEI):
    ///    - Giải phóng toàn bộ các IMEI chưa kích hoạt về lại trạng thái IN_STOCK tại Kho để dùng cho đơn khác.
    ///    - Xóa liên kết IMEI / stock_unit_id trên đơn hủy (lưu lại ghi chú đối chiếu vào cột notes).
    /// 2) Đối với các đơn đang chờ hoàn thành (như SO7-000026, SO7-000016) có mã IMEI đang bị đơn 'CHỜ-NHẬP-IMEI' giữ chỗ tạm:
    ///    - Tự động chuyển slot tạm để trả IMEI thật về IN_STOCK sẵn sàng bấm Hoàn thành ngay.
    /// </summary>
    private void RepairCancelledAndDeletedOrdersStock(SqliteConnection c)
    {
        if (!HasCol(c, "v7_orders", "status") || !HasCol(c, "v7_orders", "deleted_at") || !HasCol(c, "warehouses", "deleted_at") || !HasCol(c, "stock_units", "deleted_at") || !HasCol(c, "v7_order_lines", "imei")) return;
        var mainId = Scalar(c, "SELECT COALESCE((SELECT id FROM app_users WHERE LOWER(username)='vanlt_it' LIMIT 1), 0)");
        using var scope = mainId > 0 ? AuditRuntime.As(mainId) : null;

        var hasOrdDel = HasCol(c, "v7_orders", "deleted_at");
        var hasLineDel = HasCol(c, "v7_order_lines", "deleted_at");
        var defaultWh = Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");

        var cancelledCond = hasOrdDel
            ? "(o.status = 'CANCELLED' OR o.deleted_at IS NOT NULL)"
            : "o.status = 'CANCELLED'";

        var cancelledOrders = new List<(long OrderId, long WhId, string Notes)>();
        using (var oq = Cmd(c, $@"
            SELECT DISTINCT o.id, COALESCE(o.warehouse_id, $w), COALESCE(o.notes, '')
            FROM v7_orders o
            LEFT JOIN v7_order_lines l ON l.order_id = o.id
            WHERE {cancelledCond}
              AND COALESCE(o.order_kind, 'INSTALL') <> 'RENEWAL'
              AND (
                  (o.imei IS NOT NULL AND TRIM(o.imei) <> '' AND o.imei <> 'CHỜ-NHẬP-IMEI')
                  OR (l.imei IS NOT NULL AND TRIM(l.imei) <> '')
                  OR l.stock_unit_id IS NOT NULL
                  OR EXISTS (SELECT 1 FROM v7_stock_effects e WHERE e.order_id = o.id {(HasCol(c, "v7_stock_effects", "deleted_at") ? "AND e.deleted_at IS NULL" : "")})
              )", ("$w", defaultWh)))
        using (var or = oq.ExecuteReader())
        {
            while (or.Read())
                cancelledOrders.Add((or.GetInt64(0), or.GetInt64(1) > 0 ? or.GetInt64(1) : defaultWh, or.GetString(2)));
        }

        // Thu thập toàn bộ danh sách IMEI cần bảo vệ (từ đơn hủy/xóa mềm + đơn đang chờ xử lý) để khi đảo slot tạm không chạm vào các IMEI này
        var protectedImeis = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var protQ = Cmd(c, $@"
            SELECT DISTINCT TRIM(l.imei)
            FROM v7_order_lines l
            JOIN v7_orders o ON o.id = l.order_id
            WHERE COALESCE(o.order_kind, 'INSTALL') NOT IN ('RENEWAL', 'CONSIGNMENT')
              AND l.imei IS NOT NULL AND TRIM(l.imei) <> '' AND l.imei <> 'CHỜ-NHẬP-IMEI'
              AND ({cancelledCond} OR o.status NOT IN ('CANCELLED', 'COMPLETED'))"))
        using (var protR = protQ.ExecuteReader())
        {
            while (protR.Read())
                protectedImeis.Add(protR.GetString(0));
        }

        foreach (var ord in cancelledOrders)
        {
            var releasedImeis = new List<string>();
            var lineUnits = new List<(long StockUnitId, string Imei)>();
            using (var lq = Cmd(c, "SELECT COALESCE(stock_unit_id, 0), COALESCE(imei, '') FROM v7_order_lines WHERE order_id=$o", ("$o", ord.OrderId)))
            using (var lr = lq.ExecuteReader())
            {
                while (lr.Read())
                    lineUnits.Add((lr.GetInt64(0), lr.GetString(1).Trim()));
            }

            foreach (var (sid, imei) in lineUnits)
            {
                if (!string.IsNullOrWhiteSpace(imei) && imei != "CHỜ-NHẬP-IMEI")
                    releasedImeis.Add(imei);

                var resolvedSid = sid > 0
                    ? sid
                    : (!string.IsNullOrWhiteSpace(imei)
                        ? Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE UPPER(TRIM(imei))=UPPER($i) AND deleted_at IS NULL LIMIT 1), 0)", ("$i", imei))
                        : 0);

                if (resolvedSid > 0)
                {
                    ReclaimAnonymouslyHeldStockUnitIfNeeded(c, resolvedSid, ord.WhId, mainId > 0 ? mainId : null, protectedImeis);
                }
            }

            // Giải phóng các v7_stock_effects của chính đơn hủy này (nếu có)
            var ownEffectUnits = new List<long>();
            using (var eq = Cmd(c, "SELECT stock_unit_id FROM v7_stock_effects WHERE order_id=$o", ("$o", ord.OrderId)))
            using (var er = eq.ExecuteReader())
            {
                while (er.Read()) ownEffectUnits.Add(er.GetInt64(0));
            }
            foreach (var esid in ownEffectUnits)
            {
                DetachStockEffectToArchive(c, esid, mainId > 0 ? mainId : null);
                if (Scalar(c, "SELECT COUNT(*) FROM activations WHERE stock_unit_id=$s AND deleted_at IS NULL", ("$s", esid)) == 0)
                {
                    Run(c, "UPDATE stock_units SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$s",
                        ("$w", ord.WhId), ("$s", esid));
                }
            }

            var nextNotes = ord.Notes;
            if (releasedImeis.Count > 0 && !nextNotes.Contains("Đã hoàn kho IMEI", StringComparison.OrdinalIgnoreCase))
            {
                var imeiListStr = string.Join(", ", releasedImeis.Distinct(StringComparer.OrdinalIgnoreCase));
                nextNotes = string.IsNullOrWhiteSpace(nextNotes)
                    ? $"[Đã hoàn kho IMEI khi hủy: {imeiListStr}]"
                    : $"{nextNotes} · [Đã hoàn kho IMEI khi hủy: {imeiListStr}]";
            }

            Run(c, "UPDATE v7_order_lines SET imei=NULL, stock_unit_id=NULL, activation_id=NULL WHERE order_id=$o", ("$o", ord.OrderId));
            Run(c, "UPDATE v7_orders SET imei=NULL, notes=$n WHERE id=$o", ("$n", nextNotes), ("$o", ord.OrderId));
        }

        // Giải phóng trước các mã IMEI đang gõ trên các đơn chờ xử lý (như SO7-000026, SO7-000016) bị đơn 'CHỜ-NHẬP-IMEI' mượn tạm slot
        var pendingImeis = new List<(string Imei, long WhId)>();
        using (var pq = Cmd(c, $@"
            SELECT DISTINCT TRIM(l.imei), COALESCE(o.warehouse_id, $w)
            FROM v7_order_lines l
            JOIN v7_orders o ON o.id = l.order_id
            WHERE o.status NOT IN ('CANCELLED', 'COMPLETED')
              AND COALESCE(o.order_kind, 'INSTALL') NOT IN ('RENEWAL', 'CONSIGNMENT')
              AND l.imei IS NOT NULL AND TRIM(l.imei) <> ''
              {(hasOrdDel ? "AND o.deleted_at IS NULL" : "")}
              {(hasLineDel ? "AND l.deleted_at IS NULL" : "")}", ("$w", defaultWh)))
        using (var pr = pq.ExecuteReader())
        {
            while (pr.Read())
                pendingImeis.Add((pr.GetString(0), pr.GetInt64(1) > 0 ? pr.GetInt64(1) : defaultWh));
        }
        foreach (var (pImei, pWh) in pendingImeis)
        {
            var sid = Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE UPPER(TRIM(imei))=UPPER($i) AND deleted_at IS NULL LIMIT 1), 0)", ("$i", pImei));
            if (sid > 0)
                ReclaimAnonymouslyHeldStockUnitIfNeeded(c, sid, pWh, mainId > 0 ? mainId : null, protectedImeis);
        }

        // Đồng bộ bút toán SALE_OUT còn thiếu cho các thiết bị đã nhập kho (RECEIVE) nhưng được kích hoạt trực tiếp ngoài đơn (VD: import/kích hoạt tay)
        if (HasCol(c, "inventory_transaction_lines", "deleted_at") && HasCol(c, "inventory_transactions", "deleted_at") && HasCol(c, "activations", "deleted_at"))
        {
            var missingSaleOutUnits = new List<(long Sid, long ProdId, long WhId, long CustId, long Cost)>();
            using (var mq = Cmd(c, @"
                SELECT u.id, u.product_id, COALESCE(rtx.warehouse_id, $w), COALESCE(a.customer_id, u.customer_id, 0), COALESCE(rl.unit_cost_snapshot_vnd, 0)
                FROM stock_units u
                JOIN activations a ON a.stock_unit_id = u.id AND a.deleted_at IS NULL AND COALESCE(a.is_pre_declared, 0) = 0
                JOIN inventory_transaction_lines rl ON rl.stock_unit_id = u.id AND rl.deleted_at IS NULL
                JOIN inventory_transactions rtx ON rtx.id = rl.transaction_id AND rtx.deleted_at IS NULL AND rtx.movement_type = 'RECEIVE'
                WHERE u.status = 'INSTALLED' AND u.deleted_at IS NULL
                  AND NOT EXISTS (
                      SELECT 1 FROM inventory_transaction_lines sl
                      JOIN inventory_transactions stx ON stx.id = sl.transaction_id
                      WHERE sl.stock_unit_id = u.id AND sl.deleted_at IS NULL AND stx.deleted_at IS NULL AND stx.movement_type = 'SALE_OUT'
                  )
                GROUP BY u.id", ("$w", defaultWh)))
            using (var mr = mq.ExecuteReader())
            {
                while (mr.Read())
                    missingSaleOutUnits.Add((mr.GetInt64(0), mr.GetInt64(1), mr.GetInt64(2), mr.GetInt64(3), mr.GetInt64(4)));
            }
            foreach (var mu in missingSaleOutUnits)
            {
                var txCode = "XK-SYNC-" + mu.Sid;
                Run(c, "INSERT INTO inventory_transactions(code,movement_type,warehouse_id,customer_id,actor_user_id,notes) VALUES($code,'SALE_OUT',$w,$c,$actor,'Xuất kích hoạt trực tiếp thiết bị kho')",
                    ("$code", txCode), ("$w", mu.WhId > 0 ? mu.WhId : null), ("$c", mu.CustId > 0 ? mu.CustId : null), ("$actor", mainId > 0 ? mainId : null));
                var newTxId = Scalar(c, "SELECT last_insert_rowid()");
                Run(c, "INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd) VALUES($t,$s,$p,$cost)",
                    ("$t", newTxId), ("$s", mu.Sid), ("$p", mu.ProdId), ("$cost", mu.Cost));
            }
        }
    }

    /// <summary>
    /// Làm sạch mã IMEI bị gán trước trên các dòng Đơn ký gửi (KG7) đang ở trạng thái Đang ký gửi (HELD) hoặc Đã trả về kho (RETURNED):
    /// Đảm bảo Đơn ký gửi chỉ giữ suất theo Số lượng, chỉ hiển thị IMEI khi dòng đó thực sự đã lắp đặt (INSTALLED).
    /// </summary>
    private static void CleanPreFilledHeldConsignmentImeis(SqliteConnection c)
    {
        var hasOrdDel = HasCol(c, "v7_orders", "deleted_at");
        var hasLineDel = HasCol(c, "v7_order_lines", "deleted_at");
        if (!HasCol(c, "v7_orders", "order_kind") || !HasCol(c, "v7_order_lines", "consignment_line_status"))
            return;

        var affectedKgIds = new List<long>();
        using (var q = Cmd(c, $@"
            SELECT DISTINCT o.id
            FROM v7_orders o
            LEFT JOIN v7_order_lines l ON l.order_id = o.id {(hasLineDel ? "AND l.deleted_at IS NULL" : "")}
            WHERE o.order_kind = 'CONSIGNMENT'
              {(hasOrdDel ? "AND o.deleted_at IS NULL" : "")}
              AND (
                  (COALESCE(l.consignment_line_status, 'HELD') IN ('', 'HELD', 'RETURNED') AND l.imei IS NOT NULL AND TRIM(l.imei) <> '')
                  OR (o.imei IS NOT NULL AND TRIM(o.imei) <> '' AND NOT EXISTS (
                      SELECT 1 FROM v7_order_lines li
                      WHERE li.order_id = o.id
                        AND li.consignment_line_status = 'INSTALLED'
                        AND li.imei IS NOT NULL AND TRIM(li.imei) <> ''
                        {(hasLineDel ? "AND li.deleted_at IS NULL" : "")}
                  ))
              )"))
        using (var r = q.ExecuteReader())
        {
            while (r.Read()) affectedKgIds.Add(r.GetInt64(0));
        }

        if (affectedKgIds.Count == 0) return;

        using (AuditRuntime.AllowCompletedOrderSync())
        {
            foreach (var kgId in affectedKgIds)
            {
                Run(c, $@"UPDATE v7_order_lines
                    SET imei = NULL
                    WHERE order_id = $o
                      AND COALESCE(consignment_line_status, 'HELD') IN ('', 'HELD', 'RETURNED')
                      {(hasLineDel ? "AND deleted_at IS NULL" : "")}",
                    ("$o", kgId));
                RefreshConsignmentOrderStatus(c, kgId);
            }
        }
    }

    private static bool IsMainDeveloper(SqliteConnection c, long actor) =>
        actor > 0 && Scalar(c, "SELECT COUNT(*) FROM app_users WHERE id=$u AND is_active=1 AND LOWER(username)='vanlt_it'", ("$u", actor)) > 0;

    public bool IsMainDeveloperActor(long actor)
    {
        if (actor <= 0) return false;
        using var c = Open();
        return IsMainDeveloper(c, actor);
    }

    private static bool IsAdmin(SqliteConnection c, long actor) =>
        actor > 0 && (
            Scalar(c, "SELECT COUNT(*) FROM app_users WHERE id=$u AND is_active=1 AND (is_owner=1 OR LOWER(username)='vanlt_it')", ("$u", actor)) > 0 ||
            Scalar(c, "SELECT COUNT(*) FROM user_roles ur JOIN roles r ON r.id=ur.role_id WHERE ur.user_id=$u AND ur.deleted_at IS NULL AND r.code='ADMIN'", ("$u", actor)) > 0
        );

    public bool IsAdminActor(long actor)
    {
        if (actor <= 0) return false;
        using var c = Open();
        return IsAdmin(c, actor);
    }

    private static bool HasSinglePermissionGrant(SqliteConnection c, long actor, string permKey)
    {
        var ovr = Str(c, "SELECT COALESCE((SELECT effect FROM user_permission_overrides WHERE user_id=$u AND permission_key=$k AND deleted_at IS NULL LIMIT 1), '')",
            ("$u", actor), ("$k", permKey));
        if (ovr == "DENY") return false;
        if (ovr == "ALLOW") return true;
        return Scalar(c, @"SELECT COUNT(*) FROM role_permissions rp
            JOIN user_roles ur ON ur.role_id = rp.role_id
            WHERE ur.user_id = $u AND ur.deleted_at IS NULL AND rp.deleted_at IS NULL AND rp.permission_key = $k",
            ("$u", actor), ("$k", permKey)) > 0;
    }

    private static bool CanAdjustCompletedOrder(SqliteConnection c, long actor)
    {
        if (actor <= 0) return false;
        if (Scalar(c, "SELECT COUNT(*) FROM app_users WHERE id=$u AND is_active=1 AND deleted_at IS NULL", ("$u", actor)) == 0)
            return false;
        if (IsAdmin(c, actor))
            return true;
        if (Scalar(c, "SELECT COUNT(*) FROM user_scope_settings WHERE user_id=$u AND warehouse_mode='SELECTED'", ("$u", actor)) > 0)
            return false;
        return HasSinglePermissionGrant(c, actor, TNM.Management.Security.Permissions.OrdersView)
            && HasSinglePermissionGrant(c, actor, TNM.Management.Security.Permissions.OrdersAdjustCompleted);
    }

    public bool CanAdjustCompletedOrderActor(long actor)
    {
        if (actor <= 0) return false;
        using var c = Open();
        return CanAdjustCompletedOrder(c, actor);
    }

    private static void Role(SqliteConnection c, long actor, params string[] roles)
    {
        if (Scalar(c, "SELECT COUNT(*) FROM app_users WHERE id=$u AND is_active=1 AND (is_owner=1 OR LOWER(username)='vanlt_it')", ("$u", actor)) > 0) return;
        foreach (var role in roles)
            if (Scalar(c, "SELECT COUNT(*) FROM user_roles ur JOIN roles r ON r.id=ur.role_id WHERE ur.user_id=$u AND ur.deleted_at IS NULL AND r.code=$r", ("$u", actor), ("$r", role)) > 0) return;
        throw new UnauthorizedAccessException("Tài khoản không có vai trò phù hợp.");
    }

    private static void Event(SqliteConnection c, long id, long actor, string name) =>
        Run(c, "INSERT INTO v7_order_events(order_id,actor_id,event) VALUES($o,$a,$e)", ("$o", id), ("$a", actor), ("$e", name));

    private static (long Price, long Cost) QuoteOrderPrice(SqliteConnection c, long customerId, long productId, bool includeInstallPrice = true, long durationMonths = 12)
    {
        var dayVn = VnDateTimeHelper.TodayVn.ToString("yyyy-MM-dd");
        var cost = Scalar(c, @"SELECT COALESCE(
            (SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp WHERE gp.product_id=$p AND gp.deleted_at IS NULL AND gp.unit_cost_vnd>0 AND gp.effective_from<=$d ORDER BY gp.effective_from DESC,gp.id DESC LIMIT 1),
            NULLIF((SELECT base_cost_vnd FROM products WHERE id=$p), 0),
            0)", ("$p", productId), ("$d", dayVn));

        // Luồng chuẩn: Nhóm con HTX (sub_group_id) -> Nhóm cha (parent_id / group_id) -> Giá sản phẩm khai báo gốc (+ tự tính chuẩn theo thời hạn 6T / 12T / 24T / 36T)
        var mode = includeInstallPrice ? "INSTALLED" : "STANDARD";
        var unitPrice = GroupPriceResolver.ResolveOrderUnitPriceForDuration(c, null, customerId, productId, mode, durationMonths);
        return (unitPrice, cost);
    }

    public long PreviewUnitPrice(long customerId, long productId, bool includeInstallPrice = true, long durationMonths = 12)
    {
        if (customerId <= 0 || productId <= 0) return 0;
        using var c = Open();
        return QuoteOrderPrice(c, customerId, productId, includeInstallPrice, durationMonths).Price;
    }

    public (long StandardPrice, long InstalledPrice) PreviewPricePair(long customerId, long productId, long durationMonths = 12)
    {
        if (customerId <= 0 || productId <= 0) return (0, 0);
        using var c = Open();
        var std = QuoteOrderPrice(c, customerId, productId, includeInstallPrice: false, durationMonths: 12).Price;
        var inst = QuoteOrderPrice(c, customerId, productId, includeInstallPrice: true, durationMonths: durationMonths).Price;
        return (std, inst);
    }

    public GroupPriceResolver.PartnerOrderSupplierCostQuote PreviewPartnerOrderSupplierQuote(
        long productId,
        DateTime? atVn = null,
        long? explicitSupplierId = null,
        string? installerHint = null)
    {
        if (productId <= 0) return new GroupPriceResolver.PartnerOrderSupplierCostQuote(null, "", 0);
        using var c = Open();
        return GroupPriceResolver.ResolvePartnerOrderSupplierAndCost(c, null, productId, atVn, explicitSupplierId, installerHint);
    }

    public List<V7Order> List()
    {
        using var c = Open();
        var linesByOrder = new Dictionary<long, List<V7OrderLine>>();
        using (var lq = Cmd(c, @"SELECT l.id,l.order_id,l.product_id,p.sku,p.name,p.is_serialized,l.quantity,l.unit_price_vnd,l.unit_cost_snapshot_vnd,COALESCE(l.installer_fee_vnd,0),l.imei,COALESCE(l.plate_no,''),COALESCE(l.vin_no,''),
            l.activation_id,l.renewal_id,COALESCE(l.prev_expiry,''),COALESCE(l.new_expiry,''),COALESCE(a.notes,''),
            l.stock_unit_id,COALESCE(l.consignment_line_status,''),l.consumed_by_order_id,
            COALESCE((SELECT oc.code FROM v7_orders oc WHERE oc.id=l.consumed_by_order_id LIMIT 1),''),
            COALESCE(l.returned_at,''),
            l.supplier_id,
            COALESCE((SELECT sp.name FROM suppliers sp WHERE sp.id=l.supplier_id LIMIT 1),''),
            COALESCE(l.is_custom_cost, 0)
            FROM v7_order_lines l JOIN products p ON p.id=l.product_id
            LEFT JOIN activations a ON a.id=l.activation_id AND a.deleted_at IS NULL
            WHERE l.deleted_at IS NULL ORDER BY l.order_id DESC, l.id ASC"))
        using (var lr = lq.ExecuteReader())
        {
            while (lr.Read())
            {
                var line = new V7OrderLine(
                    lr.GetInt64(0),
                    lr.GetInt64(1),
                    lr.GetInt64(2),
                    lr.GetString(3),
                    lr.GetString(4),
                    lr.GetInt64(5) == 1,
                    lr.GetInt64(6),
                    lr.GetInt64(7),
                    lr.GetInt64(8),
                    lr.GetInt64(9),
                    lr.IsDBNull(10) ? null : lr.GetString(10),
                    lr.GetString(11),
                    lr.GetString(12),
                    lr.IsDBNull(13) ? null : lr.GetInt64(13),
                    lr.IsDBNull(14) ? null : lr.GetInt64(14),
                    lr.GetString(15),
                    lr.GetString(16),
                    lr.GetString(17),
                    lr.IsDBNull(18) ? null : lr.GetInt64(18),
                    lr.GetString(19),
                    lr.IsDBNull(20) ? null : lr.GetInt64(20),
                    lr.GetString(21),
                    lr.GetString(22),
                    lr.IsDBNull(23) ? null : lr.GetInt64(23),
                    lr.GetString(24),
                    lr.GetInt64(25) == 1);
                if (!linesByOrder.TryGetValue(line.OrderId, out var bucket))
                {
                    bucket = [];
                    linesByOrder[line.OrderId] = bucket;
                }
                bucket.Add(line);
            }
        }

        using var q = Cmd(c, @"SELECT o.id,o.code,c.name,
            COALESCE(NULLIF(o.customer_phone,''),c.phone,''),
            COALESCE(sl.code||' — '||sl.full_name, NULLIF(o.sale_source,''), NULLIF(c.source_name,''), u.display_name, ''),
            o.product_id,p.name,o.status,o.source,o.imei,w.name,o.installer,
            o.installer_employee_id,COALESCE(o.installer_fee_vnd,0),
            COALESCE(o.install_address,''),COALESCE(o.install_at,''),COALESCE(o.plate_no,''),o.unit_price_vnd,
            COALESCE(c.code,''),
            CASE
                WHEN sg.id IS NOT NULL THEN COALESCE(cg.name,'') || ' › ' || sg.name
                WHEN pg.id IS NOT NULL THEN pg.name || ' › ' || COALESCE(cg.name,'')
                ELSE COALESCE(cg.name,'-')
            END,
            COALESCE(c.representative_name,''),
            COALESCE(o.contact_name,''),COALESCE(o.duration_months,12),COALESCE(o.deduct_stock,1),
            COALESCE(o.activated_at,''),o.warehouse_id,COALESCE(o.notes,''),COALESCE(o.collect_on_delivery,0),
            COALESCE(o.seller_record_id, c.seller_id),COALESCE(o.unit_cost_snapshot_vnd,0),COALESCE(o.no_install_fee,0),
            o.customer_id,
            CASE WHEN EXISTS(SELECT 1 FROM invoices iv WHERE iv.v7_order_id=o.id AND iv.deleted_at IS NULL AND COALESCE(iv.is_locked,0)=1) THEN 1 ELSE 0 END,
            COALESCE(NULLIF(o.order_kind,''), CASE WHEN COALESCE(o.no_install_fee,0)=1 THEN 'COMMERCIAL' ELSE 'INSTALL' END),
            COALESCE(o.consignment_holder_type,''),
            o.consignment_supplier_id,
            o.parent_consignment_order_id,
            COALESCE((SELECT op.code FROM v7_orders op WHERE op.id=o.parent_consignment_order_id LIMIT 1),''),
            COALESCE(o.record_supplier_debt, 1)
            FROM v7_orders o JOIN customers c ON c.id=o.customer_id JOIN products p ON p.id=o.product_id
            LEFT JOIN customer_groups cg ON cg.id=c.group_id
            LEFT JOIN customer_groups pg ON pg.id=cg.parent_id
            LEFT JOIN customer_groups sg ON sg.id=c.sub_group_id AND sg.deleted_at IS NULL
            LEFT JOIN warehouses w ON w.id=o.warehouse_id
            LEFT JOIN app_users u ON u.id=o.seller_id
            LEFT JOIN v7_sellers sl ON sl.id=COALESCE(o.seller_record_id, c.seller_id)
            WHERE o.deleted_at IS NULL ORDER BY o.id DESC LIMIT 350");
        using var r = q.ExecuteReader();
        var list = new List<V7Order>();
        while (r.Read())
        {
            var id = r.GetInt64(0);
            var lines = linesByOrder.TryGetValue(id, out var l) ? l : [];
            var prodSummary = lines.Count <= 1
                ? (lines.Count == 1 ? $"{lines[0].ProductName} (x{lines[0].Quantity})" : r.GetString(6))
                : string.Join(", ", lines.GroupBy(x => x.ProductName).Select(g => $"{g.Key} (x{g.Sum(i => i.Quantity)})"));
            list.Add(new(
                id,
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetInt64(5),
                prodSummary,
                r.GetString(7),
                r.GetString(8),
                r.IsDBNull(9) ? null : r.GetString(9),
                r.IsDBNull(10) ? null : r.GetString(10),
                r.IsDBNull(11) ? null : r.GetString(11),
                r.IsDBNull(12) ? null : r.GetInt64(12),
                r.GetInt64(13),
                r.GetString(14),
                FormatInstallDateTime(r.GetString(15)),
                r.GetString(16),
                r.GetInt64(17),
                lines,
                r.GetString(18),
                r.GetString(19),
                r.GetString(20),
                r.GetString(21),
                r.GetInt64(22),
                r.GetInt64(23) == 1,
                r.GetString(24),
                r.IsDBNull(25) ? null : r.GetInt64(25),
                r.GetString(26),
                r.GetInt64(27) == 1,
                r.IsDBNull(28) ? null : r.GetInt64(28),
                r.GetInt64(29),
                r.GetInt64(30) == 1,
                r.GetInt64(31),
                r.GetInt64(32) == 1,
                r.GetString(33),
                r.GetString(34),
                r.IsDBNull(35) ? null : r.GetInt64(35),
                r.IsDBNull(36) ? null : r.GetInt64(36),
                r.GetString(37),
                r.GetInt64(38) == 1));
        }
        return list;
    }

    public GroupPriceResolver.RenewalSupplierCostQuote PreviewRenewalSupplierQuote(
        long customerId,
        long productId,
        int durationMonths = 12,
        DateTime? baseExpiry = null,
        DateTime? customTargetExpiry = null,
        DateTime? at = null,
        long? stockUnitId = null,
        long? explicitSupplierId = null)
    {
        if (productId <= 0) return new(null, "", 0, 0);
        using var c = Open();
        return GroupPriceResolver.ResolveRenewalSupplierAndCost(
            c, null, customerId, productId, durationMonths, baseExpiry, customTargetExpiry, at, stockUnitId, explicitSupplierId);
    }

    public static string FormatInstallDateTime(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var text = raw.Trim();
        string[] formats = [
            "dd/MM/yyyy HH:mm:ss",
            "dd/MM/yyyy HH:mm",
            "d/M/yyyy HH:mm:ss",
            "d/M/yyyy HH:mm",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd HH:mm",
            "yyyy-MM-ddTHH:mm:ss",
            "yyyy-MM-ddTHH:mm"
        ];
        if (DateTime.TryParseExact(text, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt))
            return dt.ToString("dd/MM/yyyy HH:mm:ss");
        if (DateTime.TryParse(text, System.Globalization.CultureInfo.GetCultureInfo("vi-VN"), System.Globalization.DateTimeStyles.None, out var dtVi))
            return dtVi.ToString("dd/MM/yyyy HH:mm:ss");
        return text;
    }

    private static (long? SellerRecordId, string SaleSource) ResolveOrderSeller(SqliteConnection c, long customerId, long actor, long? sellerRecordId, string? saleSource)
    {
        long? resolvedId = sellerRecordId is > 0 ? sellerRecordId.Value : null;
        string src = (saleSource ?? "").Trim();

        if (resolvedId.HasValue)
        {
            var label = Str(c, "SELECT code || ' — ' || full_name FROM v7_sellers WHERE id=$id AND deleted_at IS NULL", ("$id", resolvedId.Value));
            if (string.IsNullOrWhiteSpace(label))
                throw new InvalidOperationException("Nhân viên bán hàng đã chọn không tồn tại.");
            src = label;
            return (resolvedId, src);
        }

        if (!string.IsNullOrWhiteSpace(src))
        {
            var matched = Scalar(c, "SELECT COALESCE((SELECT id FROM v7_sellers WHERE deleted_at IS NULL AND (code=$s OR full_name=$s OR (code || ' — ' || full_name)=$s OR $s LIKE '%' || code || '%' OR $s LIKE '%' || full_name || '%') LIMIT 1), 0)", ("$s", src));
            if (matched > 0)
            {
                resolvedId = matched;
                var label = Str(c, "SELECT code || ' — ' || full_name FROM v7_sellers WHERE id=$id", ("$id", matched));
                if (!string.IsNullOrWhiteSpace(label)) src = label;
                return (resolvedId, src);
            }
        }

        var custSeller = Scalar(c, "SELECT COALESCE(seller_id, 0) FROM customers WHERE id=$id", ("$id", customerId));
        if (custSeller > 0)
        {
            var label = Str(c, "SELECT code || ' — ' || full_name FROM v7_sellers WHERE id=$id AND deleted_at IS NULL", ("$id", custSeller));
            if (!string.IsNullOrWhiteSpace(label))
                return (custSeller, string.IsNullOrWhiteSpace(src) ? label : src);
        }

        if (string.IsNullOrWhiteSpace(src))
        {
            src = Str(c, "SELECT COALESCE(NULLIF(source_name,''),(SELECT display_name FROM app_users WHERE id=$u),'') FROM customers WHERE id=$id", ("$id", customerId), ("$u", actor));
        }
        return (resolvedId, src);
    }

    public long Create(long actor, long customer, long product, string address, string notes, bool cod, string? customerPhone = null, string? installAt = null, string? saleSource = null) =>
        CreateMulti(actor, customer, [new V7OrderLineDraft(product, 1)], address, notes, cod, customerPhone, installAt, saleSource);

    public long CreateMulti(
        long actor,
        long customer,
        IReadOnlyList<V7OrderLineDraft> items,
        string address,
        string notes,
        bool cod,
        string? customerPhone = null,
        string? installAt = null,
        string? saleSource = null,
        string? contactName = null,
        long durationMonths = 12,
        long? warehouseId = null,
        bool partner = false,
        string? installer = null,
        long? installerEmployeeId = null,
        bool deductStock = true,
        long? sellerRecordId = null,
        bool noInstallFee = false,
        string orderKind = "INSTALL",
        bool completeImmediately = false,
        string? activatedDate = null,
        long? parentConsignmentOrderId = null,
        bool recordSupplierDebt = true)
    {
        var normKind = (orderKind ?? "").Trim().ToUpperInvariant() switch
        {
            "COMMERCIAL" => "COMMERCIAL",
            _ => "INSTALL"
        };
        if (normKind == "COMMERCIAL")
            noInstallFee = true;

        var validItems = (items ?? []).Where(x => x.ProductId > 0 && x.Quantity > 0).ToList();
        if (customer < 1 || validItems.Count == 0)
            throw new InvalidOperationException("Chọn khách hàng và ít nhất 1 sản phẩm cho đơn hàng.");
        if (partner && normKind != "COMMERCIAL" && string.IsNullOrWhiteSpace(installer) && !(installerEmployeeId is > 0) && !validItems.Any(x => x.SupplierId is > 0))
            throw new InvalidOperationException("Khi chọn nguồn 'Nhà cung cấp / Hãng lắp đặt', vui lòng chọn hoặc nhập tên Hãng / Nhà cung cấp.");

        var createdOrderId = Tx(actor, c => {
            Role(c, actor, "SELLER", "CSKH", "MANAGER", "ADMIN", "ACCOUNTANT", "WAREHOUSE");
            GroupPriceResolver.EnsureRenewalSupplierSchema(c);
            if (Scalar(c, "SELECT COUNT(*) FROM customers WHERE id=$id AND is_active=1 AND deleted_at IS NULL", ("$id", customer)) == 0)
                throw new InvalidOperationException("Khách hàng không hợp lệ.");

            DateTime quoteAtDate = VnDateTimeHelper.TodayVn;
            if (!string.IsNullOrWhiteSpace(activatedDate) &&
                DateTime.TryParseExact(activatedDate.Trim(), ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedQuoteAt))
            {
                quoteAtDate = parsedQuoteAt.Date;
            }

            var dur = durationMonths > 0 ? durationMonths : 12;
            var expandedLines = new List<(long ProductId, long Qty, long UnitPrice, long UnitCost, long? TargetActId, string Imei, string PlateNo, string VinNo, long? SupplierId, bool IsCustomCost, long? ReservedSid)>();
            foreach (var item in validItems)
            {
                if (item.Quantity > 100) throw new InvalidOperationException("Số lượng mỗi dòng tối đa 100.");
                if (Scalar(c, "SELECT COUNT(*) FROM products WHERE id=$id AND is_active=1 AND deleted_at IS NULL", ("$id", item.ProductId)) == 0)
                    throw new InvalidOperationException("Sản phẩm không hợp lệ.");
                var isSerialized = Scalar(c, "SELECT is_serialized FROM products WHERE id=$id", ("$id", item.ProductId)) == 1;
                var (autoPrice, unitCost) = QuoteOrderPrice(c, customer, item.ProductId, includeInstallPrice: !noInstallFee, durationMonths: dur);
                var effUnitPrice = item.CustomUnitPrice is >= 0 ? item.CustomUnitPrice.Value : autoPrice;
                long? effSupId = null;
                bool isCustCost = false;
                if (partner && !deductStock)
                {
                    var supQuote = GroupPriceResolver.ResolvePartnerOrderSupplierAndCost(c, null, item.ProductId, quoteAtDate, item.SupplierId, installer);
                    effSupId = item.SupplierId is > 0 ? item.SupplierId : supQuote.SupplierId;
                    if (!recordSupplierDebt)
                    {
                        unitCost = 0;
                    }
                    else if (item.CustomCostVnd is >= 0)
                    {
                        unitCost = item.CustomCostVnd.Value;
                        isCustCost = item.IsCustomCost || item.CustomCostVnd.Value != supQuote.UnitCostVnd;
                    }
                    else
                    {
                        unitCost = supQuote.UnitCostVnd;
                    }
                }
                else if (!deductStock)
                {
                    unitCost = 0;
                }

                var cleanImei = (item.Imei ?? "").Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(cleanImei))
                    ValidateImeiNotActiveOrPendingOnOtherOrder(c, cleanImei, 0);
                var cleanPlate = (item.PlateNo ?? "").Trim();
                var cleanVin = (item.VinNo ?? "").Trim();

                if (isSerialized)
                {
                    // Tách mỗi thiết bị IMEI thành 1 dòng riêng để báo IMEI / Biển số / VIN cho từng xe
                    for (long i = 0; i < item.Quantity; i++)
                    {
                        expandedLines.Add((
                            item.ProductId,
                            1,
                            effUnitPrice,
                            unitCost,
                            i == 0 ? item.TargetActivationId : null,
                            i == 0 ? cleanImei : "",
                            i == 0 ? cleanPlate : "",
                            i == 0 ? cleanVin : "",
                            effSupId,
                            isCustCost,
                            i == 0 && item.ReservedStockUnitId is > 0 ? item.ReservedStockUnitId : null));
                    }
                }
                else
                {
                    expandedLines.Add((item.ProductId, item.Quantity, effUnitPrice, unitCost, null, "", "", "", effSupId, isCustCost, null));
                }
            }

            var totalPrice = expandedLines.Sum(x => x.UnitPrice * x.Qty);
            var totalCost = expandedLines.Sum(x => x.UnitCost * x.Qty);
            var totalQty = expandedLines.Sum(x => x.Qty);
            var primaryProduct = expandedLines[0].ProductId;

            var contact = (contactName ?? "").Trim();
            var phone = !string.IsNullOrWhiteSpace(customerPhone) ? customerPhone.Trim() : Str(c, "SELECT COALESCE(phone,'') FROM customers WHERE id=$id", ("$id", customer));
            var (resolvedSellerId, src) = ResolveOrderSeller(c, customer, actor, sellerRecordId, saleSource);
            var addr = !string.IsNullOrWhiteSpace(address) ? address.Trim() : Str(c, "SELECT COALESCE(address,'') FROM customers WHERE id=$id", ("$id", customer));
            var when = !string.IsNullOrWhiteSpace(installAt) ? FormatInstallDateTime(installAt) : DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss");
            var headerImeis = expandedLines.Where(x => !string.IsNullOrWhiteSpace(x.Imei)).Select(x => x.Imei).Distinct().ToList();
            var headerPlates = expandedLines.Where(x => !string.IsNullOrWhiteSpace(x.PlateNo)).Select(x => x.PlateNo).Distinct().ToList();
            var headerVins = expandedLines.Where(x => !string.IsNullOrWhiteSpace(x.VinNo)).Select(x => x.VinNo).Distinct().ToList();

            var effInstaller = (installer ?? "").Trim();
            if (partner && string.IsNullOrWhiteSpace(effInstaller))
            {
                var firstSupId = expandedLines.Select(x => x.SupplierId).FirstOrDefault(s => s is > 0);
                if (firstSupId is > 0)
                    effInstaller = Str(c, "SELECT COALESCE(name,'') FROM suppliers WHERE id=$s", ("$s", firstSupId.Value));
            }
            if (normKind == "COMMERCIAL" && string.IsNullOrWhiteSpace(effInstaller) && !(installerEmployeeId is > 0))
            {
                effInstaller = partner ? "Nhà cung cấp / Hãng đi lắp" : "Bán thương mại (Không lắp đặt)";
            }

            Run(c, @"INSERT INTO v7_orders(code,order_kind,customer_id,seller_id,seller_record_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,contact_name,customer_phone,sale_source,duration_months,deduct_stock,no_install_fee,source,install_address,install_at,plate_no,vin_no,imei,notes,collect_on_delivery,parent_consignment_order_id,record_supplier_debt)
                VALUES(lower(hex(randomblob(16))),$kind,$c,$s,$sellerRec,$p,$qty,$price,$cost,$contact,$phone,$src,$dur,$deduct,$noInst,$source,$a,$at,$plate,$vin,$imei,$n,$cod,$parentKg,$recSupDebt)",
                ("$kind", normKind), ("$c", customer), ("$s", actor), ("$sellerRec", resolvedSellerId), ("$p", primaryProduct), ("$qty", totalQty), ("$price", totalPrice), ("$cost", totalCost),
                ("$contact", contact), ("$phone", phone), ("$src", src), ("$dur", dur), ("$deduct", deductStock ? 1 : 0),
                ("$noInst", noInstallFee ? 1 : 0),
                ("$source", partner ? "PARTNER" : "INTERNAL"),
                ("$a", addr), ("$at", when),
                ("$plate", string.Join(", ", headerPlates)),
                ("$vin", string.Join(", ", headerVins)),
                ("$imei", headerImeis.Count > 0 ? string.Join(", ", headerImeis) : null),
                ("$n", notes ?? ""), ("$cod", cod ? 1 : 0),
                ("$parentKg", parentConsignmentOrderId is > 0 ? parentConsignmentOrderId.Value : null),
                ("$recSupDebt", recordSupplierDebt ? 1 : 0));
            var id = Scalar(c, "SELECT last_insert_rowid()");
            var codePrefix = normKind == "COMMERCIAL" ? "TM7" : "SO7";
            Run(c, "UPDATE v7_orders SET code=$code WHERE id=$id", ("$code", $"{codePrefix}-{id:000000}"), ("$id", id));

            foreach (var line in expandedLines)
            {
                Run(c, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,imei,plate_no,vin_no,activation_id,supplier_id,is_custom_cost,stock_unit_id)
                    VALUES($o,$p,$q,$price,$cost,$imei,$plate,$vin,$actId,$supId,$isCustCost,$sid)",
                    ("$o", id), ("$p", line.ProductId), ("$q", line.Qty), ("$price", line.UnitPrice), ("$cost", line.UnitCost),
                    ("$imei", string.IsNullOrWhiteSpace(line.Imei) ? null : line.Imei),
                    ("$plate", line.PlateNo), ("$vin", line.VinNo), ("$actId", line.TargetActId),
                    ("$supId", line.SupplierId is > 0 ? line.SupplierId.Value : null),
                    ("$isCustCost", line.IsCustomCost ? 1 : 0),
                    ("$sid", line.ReservedSid is > 0 ? line.ReservedSid.Value : null));
            }

            Event(c, id, actor, "CREATED");

            // Nếu CSKH đã chọn Kho hoặc Đơn vị / Hãng lắp đặt ngay khi tạo đơn thì ghi nhận luôn (nhưng chưa trừ tồn kho cho đến khi Hoàn thành)
            if (warehouseId is > 0 && Scalar(c, "SELECT COUNT(*) FROM warehouses WHERE id=$w AND deleted_at IS NULL", ("$w", warehouseId.Value)) > 0)
            {
                Run(c, "UPDATE v7_orders SET status='APPROVED',warehouse_id=$w WHERE id=$id", ("$w", warehouseId.Value), ("$id", id));
                Event(c, id, actor, "APPROVED");
            }
            if ((installerEmployeeId is > 0) || !string.IsNullOrWhiteSpace(effInstaller))
            {
                ApplyDispatchInternal(c, actor, id, partner, effInstaller, installerEmployeeId, deductStock, warehouseId);
            }
            if (headerImeis.Count > 0)
            {
                Run(c, "UPDATE v7_orders SET status='REPORTED' WHERE id=$id AND status NOT IN ('COMPLETED','CANCELLED')", ("$id", id));
            }

            return id;
        });

        if (completeImmediately)
        {
            Complete(actor, createdOrderId, activatedDate);
        }

        return createdOrderId;
    }

    private static long EnsureInternalConsignmentCustomer(SqliteConnection c)
    {
        var existingId = Scalar(c, "SELECT COALESCE((SELECT id FROM customers WHERE UPPER(code)='KH_KYGUI_NOIBO' LIMIT 1), 0)");
        if (existingId > 0)
        {
            if (HasCol(c, "customers", "deleted_at"))
                Run(c, "UPDATE customers SET is_active=1, deleted_at=NULL WHERE id=$id", ("$id", existingId));
            else
                Run(c, "UPDATE customers SET is_active=1 WHERE id=$id", ("$id", existingId));
            return existingId;
        }

        var grpId = Scalar(c, "SELECT COALESCE((SELECT id FROM customer_groups WHERE deleted_at IS NULL ORDER BY id ASC LIMIT 1), 0)");
        if (grpId <= 0)
        {
            Run(c, "INSERT INTO customer_groups(code,name) VALUES('KY_GUI','Nhóm Ký gửi / Đối tác')");
            grpId = Scalar(c, "SELECT last_insert_rowid()");
        }
        Run(c, @"INSERT INTO customers(group_id,code,name,source_type,source_name,phone,address,is_active)
            VALUES($g,'KH_KYGUI_NOIBO','Kho Ký gửi Kỹ thuật / Đối tác (Chờ báo khách lắp)','AGENCY','Nội bộ','','Kho Ký gửi ngoài',1)",
            ("$g", grpId));
        return Scalar(c, "SELECT last_insert_rowid()");
    }

    private static void RefreshConsignmentOrderStatus(SqliteConnection c, long kgOrderId)
    {
        if (kgOrderId <= 0) return;
        var kind = Str(c, "SELECT COALESCE(order_kind,'') FROM v7_orders WHERE id=$id AND deleted_at IS NULL", ("$id", kgOrderId));
        if (!string.Equals(kind, "CONSIGNMENT", StringComparison.OrdinalIgnoreCase)) return;
        var curSt = Str(c, "SELECT COALESCE(status,'') FROM v7_orders WHERE id=$id", ("$id", kgOrderId));
        if (curSt == "CANCELLED") return;

        var heldQty = Scalar(c, "SELECT COALESCE(SUM(quantity),0) FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL AND COALESCE(consignment_line_status,'HELD') IN ('','HELD')", ("$o", kgOrderId));
        var instQty = Scalar(c, "SELECT COALESCE(SUM(quantity),0) FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL AND consignment_line_status='INSTALLED'", ("$o", kgOrderId));
        var retQty = Scalar(c, "SELECT COALESCE(SUM(quantity),0) FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL AND consignment_line_status='RETURNED'", ("$o", kgOrderId));

        var imeis = new List<string>();
        var plates = new List<string>();
        using (var lq = Cmd(c, "SELECT COALESCE(imei,''), COALESCE(plate_no,'') FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL AND consignment_line_status='INSTALLED' ORDER BY id", ("$o", kgOrderId)))
        using (var lr = lq.ExecuteReader())
        {
            while (lr.Read())
            {
                var im = lr.GetString(0).Trim();
                var pl = lr.GetString(1).Trim();
                if (!string.IsNullOrWhiteSpace(im)) imeis.Add(im);
                if (!string.IsNullOrWhiteSpace(pl)) plates.Add(pl);
            }
        }

        var nextSt = (heldQty <= 0 && (instQty > 0 || retQty > 0))
            ? "COMPLETED"
            : ((instQty > 0 || retQty > 0) ? "REPORTED" : "DISPATCHED");

        using (AuditRuntime.AllowCompletedOrderSync())
        {
            Run(c, @"UPDATE v7_orders
                SET status=$st,
                    imei=$imei,
                    plate_no=$plate,
                    completed_at=CASE WHEN $st='COMPLETED' THEN COALESCE(completed_at, CURRENT_TIMESTAMP) ELSE completed_at END
                WHERE id=$id",
                ("$st", nextSt),
                ("$imei", imeis.Count > 0 ? string.Join(", ", imeis.Distinct()) : null),
                ("$plate", string.Join(", ", plates.Distinct())),
                ("$id", kgOrderId));
        }
    }

    private static void MarkConsignmentUnitInstalled(
        SqliteConnection c,
        long kgOrderId,
        long stockUnitId,
        long childOrderId,
        string imei,
        string plateNo,
        string vinNo,
        long? specificKgLineId = null)
    {
        if (kgOrderId <= 0) return;
        using (AuditRuntime.AllowCompletedOrderSync())
        {
            long alreadyInstalledLineId = Scalar(c, @"SELECT COALESCE((SELECT id FROM v7_order_lines
                WHERE order_id=$o AND deleted_at IS NULL AND consignment_line_status='INSTALLED'
                  AND (($lid>0 AND id=$lid) OR ($sid>0 AND stock_unit_id=$sid))
                ORDER BY id ASC LIMIT 1), 0)",
                ("$o", kgOrderId), ("$lid", specificKgLineId ?? 0), ("$sid", stockUnitId));

            long targetLineId = alreadyInstalledLineId;
            if (targetLineId <= 0 && specificKgLineId is > 0)
            {
                targetLineId = Scalar(c, @"SELECT COALESCE((SELECT id FROM v7_order_lines
                    WHERE id=$lid AND order_id=$o AND deleted_at IS NULL AND COALESCE(consignment_line_status,'HELD') IN ('','HELD') LIMIT 1), 0)",
                    ("$lid", specificKgLineId.Value), ("$o", kgOrderId));
            }
            if (targetLineId <= 0 && stockUnitId > 0)
            {
                targetLineId = Scalar(c, @"SELECT COALESCE((SELECT id FROM v7_order_lines
                    WHERE order_id=$o AND stock_unit_id=$sid AND deleted_at IS NULL AND COALESCE(consignment_line_status,'HELD') IN ('','HELD')
                    ORDER BY id ASC LIMIT 1), 0)",
                    ("$o", kgOrderId), ("$sid", stockUnitId));
            }
            if (targetLineId <= 0 && stockUnitId > 0)
            {
                var prodId = Scalar(c, "SELECT COALESCE((SELECT product_id FROM stock_units WHERE id=$sid), 0)", ("$sid", stockUnitId));
                if (prodId > 0)
                {
                    targetLineId = Scalar(c, @"SELECT COALESCE((SELECT id FROM v7_order_lines
                        WHERE order_id=$o AND product_id=$p AND stock_unit_id IS NULL AND deleted_at IS NULL AND COALESCE(consignment_line_status,'HELD') IN ('','HELD')
                        ORDER BY id ASC LIMIT 1), 0)",
                        ("$o", kgOrderId), ("$p", prodId));
                }
            }

            if (targetLineId > 0)
            {
                Run(c, @"UPDATE v7_order_lines
                    SET consignment_line_status='INSTALLED',
                        consumed_by_order_id=$child,
                        stock_unit_id=CASE WHEN $sid>0 THEN $sid ELSE stock_unit_id END,
                        imei=CASE WHEN $imei<>'' THEN $imei ELSE imei END,
                        plate_no=CASE WHEN $plate<>'' THEN $plate ELSE plate_no END,
                        vin_no=CASE WHEN $vin<>'' THEN $vin ELSE vin_no END
                    WHERE id=$lid",
                    ("$child", childOrderId),
                    ("$sid", stockUnitId),
                    ("$imei", (imei ?? "").Trim()),
                    ("$plate", (plateNo ?? "").Trim()),
                    ("$vin", (vinNo ?? "").Trim()),
                    ("$lid", targetLineId));
            }

            if (stockUnitId > 0)
            {
                Run(c, "UPDATE stock_units SET consigned_holder_type='', consigned_supplier_id=NULL, consigned_holder_name='' WHERE id=$sid",
                    ("$sid", stockUnitId));
            }

            if (childOrderId > 0 && childOrderId != kgOrderId)
            {
                Run(c, "UPDATE v7_orders SET parent_consignment_order_id=COALESCE(parent_consignment_order_id, $kg) WHERE id=$child",
                    ("$kg", kgOrderId), ("$child", childOrderId));
            }

            RefreshConsignmentOrderStatus(c, kgOrderId);
        }
    }

    private static void ReleaseOrSwapExistingSlotIntoTargetUnit(
        SqliteConnection c,
        long currentSid,
        long targetOtherId,
        long targetProdId,
        string targetStatus,
        long orderId,
        long customerId,
        long defaultWh,
        string cleanImei,
        string cleanPlate,
        string cleanVin)
    {
        if (targetStatus is "CONSIGNED" or "TECHNICIAN")
        {
            var heldKgLineId = Scalar(c, @"SELECT COALESCE((SELECT id FROM v7_order_lines
                WHERE stock_unit_id=$oid AND deleted_at IS NULL
                  AND COALESCE(consignment_line_status,'HELD') IN ('','HELD')
                ORDER BY id ASC LIMIT 1), 0)", ("$oid", targetOtherId));

            if (heldKgLineId > 0)
            {
                using var hq = Cmd(c, "SELECT status, customer_id, employee_id, consigned_order_id, COALESCE(consigned_holder_type,''), consigned_supplier_id, COALESCE(consigned_holder_name,'') FROM stock_units WHERE id=$id", ("$id", targetOtherId));
                using var hr = hq.ExecuteReader();
                if (hr.Read())
                {
                    var hSt = hr.GetString(0);
                    object hCust = hr.IsDBNull(1) ? DBNull.Value : hr.GetInt64(1);
                    object hEmp = hr.IsDBNull(2) ? DBNull.Value : hr.GetInt64(2);
                    object hOrd = hr.IsDBNull(3) ? DBNull.Value : hr.GetInt64(3);
                    var hType = hr.GetString(4);
                    object hSup = hr.IsDBNull(5) ? DBNull.Value : hr.GetInt64(5);
                    var hName = hr.GetString(6);
                    hr.Close();

                    Run(c, @"UPDATE stock_units
                        SET status=$st, warehouse_id=NULL, customer_id=$cust, employee_id=$emp,
                            consigned_order_id=$ord, consigned_holder_type=$ht, consigned_supplier_id=$sup, consigned_holder_name=$hn,
                            updated_at=CURRENT_TIMESTAMP
                        WHERE id=$sid",
                        ("$st", hSt), ("$cust", hCust), ("$emp", hEmp), ("$ord", hOrd), ("$ht", hType), ("$sup", hSup), ("$hn", hName), ("$sid", currentSid));
                    using (AuditRuntime.AllowCompletedOrderSync())
                    {
                        Run(c, "UPDATE v7_order_lines SET stock_unit_id=$sid, imei=NULL WHERE id=$klid", ("$sid", currentSid), ("$klid", heldKgLineId));
                    }
                    Run(c, @"UPDATE inventory_transaction_lines SET stock_unit_id=$sid
                        WHERE stock_unit_id=$oid AND deleted_at IS NULL
                          AND transaction_id IN (SELECT id FROM inventory_transactions WHERE movement_type IN ('CONSIGN_OUT','TECH_OUT'))
                          AND NOT EXISTS (SELECT 1 FROM inventory_transaction_lines x WHERE x.transaction_id=inventory_transaction_lines.transaction_id AND x.stock_unit_id=$sid)",
                        ("$sid", currentSid), ("$oid", targetOtherId));
                    Run(c, @"UPDATE stock_units
                        SET status='INSTALLED', warehouse_id=NULL, customer_id=$c, employee_id=NULL,
                            consigned_holder_type='', consigned_supplier_id=NULL, consigned_holder_name='',
                            updated_at=CURRENT_TIMESTAMP
                        WHERE id=$oid",
                        ("$c", customerId), ("$oid", targetOtherId));
                }
            }
            else
            {
                var otherKgId = Scalar(c, "SELECT COALESCE(consigned_order_id, 0) FROM stock_units WHERE id=$oid", ("$oid", targetOtherId));
                Run(c, "UPDATE stock_units SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, consigned_order_id=NULL, consigned_holder_type='', consigned_supplier_id=NULL, consigned_holder_name='', updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                    ("$w", defaultWh), ("$sid", currentSid));
                Run(c, "UPDATE stock_units SET status='INSTALLED', warehouse_id=NULL, customer_id=$c, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$oid",
                    ("$c", customerId), ("$oid", targetOtherId));
                if (otherKgId > 0)
                    MarkConsignmentUnitInstalled(c, otherKgId, targetOtherId, orderId, cleanImei, cleanPlate, cleanVin);
            }
        }
        else
        {
            Run(c, "UPDATE stock_units SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, consigned_order_id=NULL, consigned_holder_type='', consigned_supplier_id=NULL, consigned_holder_name='', updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                ("$w", defaultWh), ("$sid", currentSid));
            Run(c, "UPDATE stock_units SET status='INSTALLED', warehouse_id=NULL, customer_id=$c, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$oid",
                ("$c", customerId), ("$oid", targetOtherId));
        }

        Run(c, @"UPDATE inventory_transaction_lines SET stock_unit_id=$oid, product_id=$op
            WHERE stock_unit_id=$sid AND deleted_at IS NULL
              AND transaction_id IN (SELECT id FROM inventory_transactions WHERE movement_type='SALE_OUT')
              AND NOT EXISTS (SELECT 1 FROM inventory_transaction_lines x WHERE x.transaction_id=inventory_transaction_lines.transaction_id AND x.stock_unit_id=$oid)",
            ("$oid", targetOtherId), ("$op", targetProdId), ("$sid", currentSid));
        Run(c, "UPDATE v7_stock_effects SET stock_unit_id=$oid WHERE order_id=$o AND stock_unit_id=$sid",
            ("$oid", targetOtherId), ("$o", orderId), ("$sid", currentSid));
    }

    private static void SyncSupplementedChildOrderToParentConsignment(SqliteConnection c, long childOrderId)
    {
        if (childOrderId <= 0) return;
        var parentKgId = Scalar(c, "SELECT COALESCE(parent_consignment_order_id, 0) FROM v7_orders WHERE id=$id", ("$id", childOrderId));
        if (parentKgId <= 0) return;

        var childSerLines = new List<(long Sid, string Imei, string Plate, string Vin)>();
        using (var cq = Cmd(c, @"SELECT COALESCE(l.stock_unit_id,0), COALESCE(l.imei,''), COALESCE(l.plate_no,''), COALESCE(l.vin_no,'')
            FROM v7_order_lines l JOIN products p ON p.id=l.product_id
            WHERE l.order_id=$o AND l.deleted_at IS NULL AND p.is_serialized=1 ORDER BY l.id ASC", ("$o", childOrderId)))
        using (var cr = cq.ExecuteReader())
        {
            while (cr.Read())
                childSerLines.Add((cr.GetInt64(0), cr.GetString(1).Trim(), cr.GetString(2).Trim(), cr.GetString(3).Trim()));
        }

        var kgInstLines = new List<(long KgLineId, long Sid)>();
        using (var kq = Cmd(c, @"SELECT l.id, COALESCE(l.stock_unit_id,0)
            FROM v7_order_lines l JOIN products p ON p.id=l.product_id
            WHERE l.order_id=$kg AND l.consumed_by_order_id=$o AND l.consignment_line_status='INSTALLED' AND l.deleted_at IS NULL AND p.is_serialized=1
            ORDER BY l.id ASC", ("$kg", parentKgId), ("$o", childOrderId)))
        using (var kr = kq.ExecuteReader())
        {
            while (kr.Read())
                kgInstLines.Add((kr.GetInt64(0), kr.GetInt64(1)));
        }

        if (childSerLines.Count == 0 || kgInstLines.Count == 0) return;

        using (AuditRuntime.AllowCompletedOrderSync())
        {
            var matchedKgIds = new HashSet<long>();
            var unmatchedChild = new List<(long Sid, string Imei, string Plate, string Vin)>();

            foreach (var cl in childSerLines)
            {
                var exact = kgInstLines.FirstOrDefault(k => !matchedKgIds.Contains(k.KgLineId) && k.Sid > 0 && k.Sid == cl.Sid);
                if (exact.KgLineId > 0)
                {
                    matchedKgIds.Add(exact.KgLineId);
                    Run(c, "UPDATE v7_order_lines SET stock_unit_id=$sid, imei=$im, plate_no=$pl, vin_no=$vn WHERE id=$lid",
                        ("$sid", cl.Sid > 0 ? cl.Sid : null),
                        ("$im", string.IsNullOrWhiteSpace(cl.Imei) ? null : cl.Imei),
                        ("$pl", cl.Plate),
                        ("$vn", cl.Vin),
                        ("$lid", exact.KgLineId));
                }
                else
                {
                    unmatchedChild.Add(cl);
                }
            }

            var remKg = kgInstLines.Where(k => !matchedKgIds.Contains(k.KgLineId)).ToList();
            for (int i = 0; i < Math.Min(unmatchedChild.Count, remKg.Count); i++)
            {
                var cl = unmatchedChild[i];
                var kl = remKg[i];
                Run(c, "UPDATE v7_order_lines SET stock_unit_id=$sid, imei=$im, plate_no=$pl, vin_no=$vn WHERE id=$lid",
                    ("$sid", cl.Sid > 0 ? cl.Sid : null),
                    ("$im", string.IsNullOrWhiteSpace(cl.Imei) ? null : cl.Imei),
                    ("$pl", cl.Plate),
                    ("$vn", cl.Vin),
                    ("$lid", kl.KgLineId));
            }

            RefreshConsignmentOrderStatus(c, parentKgId);
        }
    }

    public List<V7ConsignedStockChoice> GetActiveConsignedStockChoices()
    {
        using var c = Open();
        using var q = Cmd(c, @"
            SELECT o.id,
                   o.code,
                   l.id,
                   l.stock_unit_id,
                   l.product_id,
                   p.sku,
                   p.name,
                   p.is_serialized,
                   l.quantity,
                   COALESCE(l.imei, ''),
                   l.unit_price_vnd,
                   COALESCE(o.consignment_holder_type, 'CUSTOMER'),
                   CASE
                       WHEN COALESCE(o.consignment_holder_type,'')='TECHNICIAN' THEN 'Kỹ thuật: ' || COALESCE(NULLIF(o.installer,''), 'Nhân sự KT')
                       WHEN COALESCE(o.consignment_holder_type,'')='SUPPLIER' THEN 'NCC: ' || COALESCE(NULLIF(o.installer,''), 'Nhà cung cấp')
                       WHEN COALESCE(o.consignment_holder_type,'')='PARTNER' THEN 'Đối tác: ' || COALESCE(NULLIF(o.installer,''), 'Đối tác')
                       ELSE 'ĐL/KH: ' || c.name
                   END,
                   o.customer_id,
                   c.name,
                   o.installer_employee_id,
                   o.consignment_supplier_id
            FROM v7_order_lines l
            JOIN v7_orders o ON o.id = l.order_id
            JOIN products p ON p.id = l.product_id
            JOIN customers c ON c.id = o.customer_id
            LEFT JOIN stock_units u ON u.id = l.stock_unit_id
            WHERE o.deleted_at IS NULL
              AND l.deleted_at IS NULL
              AND o.order_kind = 'CONSIGNMENT'
              AND o.status NOT IN ('CANCELLED', 'COMPLETED')
              AND COALESCE(l.consignment_line_status, 'HELD') IN ('', 'HELD')
            ORDER BY o.id DESC, l.id ASC");
        using var r = q.ExecuteReader();
        var res = new List<V7ConsignedStockChoice>();
        while (r.Read())
        {
            res.Add(new V7ConsignedStockChoice(
                r.GetInt64(0),
                r.GetString(1),
                r.GetInt64(2),
                r.IsDBNull(3) ? null : r.GetInt64(3),
                r.GetInt64(4),
                r.GetString(5),
                r.GetString(6),
                r.GetInt64(7) == 1,
                r.GetInt64(8),
                r.GetString(9),
                r.GetInt64(10),
                r.GetString(11),
                r.GetString(12),
                r.GetInt64(13),
                r.GetString(14),
                r.IsDBNull(15) ? null : r.GetInt64(15),
                r.IsDBNull(16) ? null : r.GetInt64(16)));
        }
        return res;
    }

    /// <summary>
    /// 4/ Đơn ký gửi (KG7): Xuất thiết bị từ Kho khả dụng (IN_STOCK) sang trạng thái Ký gửi / Kỹ thuật giữ (CONSIGNED / TECHNICIAN),
    /// ghi nhận rõ Người giữ (Đại lý-KH / Kỹ thuật / Nhà cung cấp / Đối tác), CHƯA sinh công nợ SALE và CHƯA kích hoạt hạn thuê bao.
    /// </summary>
    public (long OrderId, string OrderCode, int ConsignedCount) CreateConsignmentOrder(
        long actor,
        string holderType,
        long? customerId,
        long? technicianEmployeeId,
        long? supplierId,
        string? partnerHolderName,
        long warehouseId,
        IReadOnlyList<V7OrderLineDraft> items,
        string address = "",
        string notes = "",
        string? contactName = null,
        string? customerPhone = null,
        long? sellerRecordId = null,
        string? saleSource = null,
        bool noInstallFee = false,
        long durationMonths = 12)
    {
        var normHolderType = (holderType ?? "CUSTOMER").Trim().ToUpperInvariant() switch
        {
            "TECHNICIAN" => "TECHNICIAN",
            "SUPPLIER" => "SUPPLIER",
            "PARTNER" => "PARTNER",
            _ => "CUSTOMER"
        };

        var validItems = (items ?? []).Where(x => x.ProductId > 0 && x.Quantity > 0).ToList();
        if (validItems.Count == 0)
            throw new InvalidOperationException("Vui lòng chọn ít nhất 1 sản phẩm để xuất ký gửi.");

        var res = Tx(actor, c =>
        {
            Role(c, actor, "SELLER", "CSKH", "MANAGER", "ADMIN", "ACCOUNTANT", "WAREHOUSE");

            var effWh = warehouseId > 0
                ? warehouseId
                : Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id ASC LIMIT 1), 0)");
            if (effWh <= 0 || Scalar(c, "SELECT COUNT(*) FROM warehouses WHERE id=$w AND deleted_at IS NULL", ("$w", effWh)) == 0)
                throw new InvalidOperationException("Vui lòng chọn Kho xuất ký gửi hợp lệ.");

            long effCustomerId;
            long? effEmpId = null;
            long? effSupId = null;
            string holderLabel;
            string installerField;
            bool isPartnerSource = false;

            if (normHolderType == "TECHNICIAN")
            {
                if (!(technicianEmployeeId is > 0))
                    throw new InvalidOperationException("Vui lòng chọn Nhân sự Kỹ thuật nhận giữ thiết bị ký gửi.");
                var empName = Str(c, "SELECT COALESCE(full_name,'') FROM employees WHERE id=$id AND deleted_at IS NULL", ("$id", technicianEmployeeId.Value));
                if (string.IsNullOrWhiteSpace(empName))
                    throw new InvalidOperationException("Không tìm thấy nhân sự Kỹ thuật đã chọn.");
                effEmpId = technicianEmployeeId.Value;
                effCustomerId = (customerId is > 0 && Scalar(c, "SELECT COUNT(*) FROM customers WHERE id=$id AND deleted_at IS NULL", ("$id", customerId.Value)) > 0)
                    ? customerId.Value
                    : EnsureInternalConsignmentCustomer(c);
                installerField = empName;
                holderLabel = $"KT: {empName}";
            }
            else if (normHolderType == "SUPPLIER")
            {
                if (!(supplierId is > 0))
                    throw new InvalidOperationException("Vui lòng chọn Nhà cung cấp (NCC) nhận giữ thiết bị ký gửi.");
                var supName = Str(c, "SELECT COALESCE(name,'') FROM suppliers WHERE id=$id AND deleted_at IS NULL", ("$id", supplierId.Value));
                if (string.IsNullOrWhiteSpace(supName))
                    throw new InvalidOperationException("Không tìm thấy Nhà cung cấp đã chọn.");
                effSupId = supplierId.Value;
                effCustomerId = (customerId is > 0 && Scalar(c, "SELECT COUNT(*) FROM customers WHERE id=$id AND deleted_at IS NULL", ("$id", customerId.Value)) > 0)
                    ? customerId.Value
                    : EnsureInternalConsignmentCustomer(c);
                installerField = supName;
                holderLabel = $"NCC: {supName}";
                isPartnerSource = true;
            }
            else if (normHolderType == "PARTNER")
            {
                var pName = (partnerHolderName ?? "").Trim();
                if (string.IsNullOrWhiteSpace(pName))
                    throw new InvalidOperationException("Vui lòng nhập tên Đối tác / CTV nhận giữ thiết bị ký gửi.");
                effCustomerId = (customerId is > 0 && Scalar(c, "SELECT COUNT(*) FROM customers WHERE id=$id AND deleted_at IS NULL", ("$id", customerId.Value)) > 0)
                    ? customerId.Value
                    : EnsureInternalConsignmentCustomer(c);
                installerField = pName;
                holderLabel = $"Đối tác: {pName}";
                isPartnerSource = true;
            }
            else
            {
                if (!(customerId is > 0) || Scalar(c, "SELECT COUNT(*) FROM customers WHERE id=$id AND is_active=1 AND deleted_at IS NULL", ("$id", customerId.Value)) == 0)
                    throw new InvalidOperationException("Vui lòng chọn Đại lý / HTX / Khách hàng nhận ký gửi.");
                effCustomerId = customerId.Value;
                var custName = Str(c, "SELECT COALESCE(name,'') FROM customers WHERE id=$id", ("$id", effCustomerId));
                installerField = !string.IsNullOrWhiteSpace(partnerHolderName) ? partnerHolderName.Trim() : "Ký gửi Đại lý / Khách hàng";
                holderLabel = $"ĐL/KH: {custName}";
            }

            var dur = durationMonths > 0 ? durationMonths : 12;
            var expandedLines = new List<(long ProductId, string ProductName, bool IsSerialized, string ProductKind, long Qty, long UnitPrice, long UnitCost, string RequestedImei)>();
            var seenImeis = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in validItems)
            {
                if (item.Quantity > 200) throw new InvalidOperationException("Số lượng ký gửi mỗi dòng tối đa 200.");
                using var pq = Cmd(c, @"SELECT p.name, p.is_serialized, COALESCE(m.product_kind,'GOODS')
                    FROM products p LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
                    WHERE p.id=$id AND p.is_active=1 AND p.deleted_at IS NULL", ("$id", item.ProductId));
                using var pr = pq.ExecuteReader();
                if (!pr.Read()) throw new InvalidOperationException("Sản phẩm không hợp lệ hoặc đã ngừng kinh doanh.");
                var pName = pr.GetString(0);
                var isSer = pr.GetInt64(1) == 1;
                var pKind = pr.GetString(2);
                pr.Close();

                var (autoPrice, unitCost) = QuoteOrderPrice(c, effCustomerId, item.ProductId, includeInstallPrice: !noInstallFee, durationMonths: dur);
                var effPrice = item.CustomUnitPrice is >= 0 ? item.CustomUnitPrice.Value : autoPrice;
                var reqImei = (item.Imei ?? "").Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(reqImei))
                {
                    if (!seenImeis.Add(reqImei))
                        throw new InvalidOperationException($"Mã IMEI '{reqImei}' bị trùng lặp trong cùng đơn ký gửi.");
                    ValidateImeiNotActiveOrPendingOnOtherOrder(c, reqImei, 0);
                }

                if (isSer)
                {
                    for (long i = 0; i < item.Quantity; i++)
                        expandedLines.Add((item.ProductId, pName, true, pKind, 1, effPrice, unitCost, i == 0 ? reqImei : ""));
                }
                else
                {
                    expandedLines.Add((item.ProductId, pName, false, pKind, item.Quantity, effPrice, unitCost, ""));
                }
            }

            var totalPrice = expandedLines.Sum(x => x.UnitPrice * x.Qty);
            var totalCost = expandedLines.Sum(x => x.UnitCost * x.Qty);
            var totalQty = expandedLines.Sum(x => x.Qty);
            var primaryProd = expandedLines[0].ProductId;

            var contact = (contactName ?? "").Trim();
            var phone = !string.IsNullOrWhiteSpace(customerPhone) ? customerPhone.Trim() : Str(c, "SELECT COALESCE(phone,'') FROM customers WHERE id=$id", ("$id", effCustomerId));
            var (resolvedSellerId, src) = ResolveOrderSeller(c, effCustomerId, actor, sellerRecordId, saleSource);
            var addr = !string.IsNullOrWhiteSpace(address) ? address.Trim() : Str(c, "SELECT COALESCE(address,'') FROM customers WHERE id=$id", ("$id", effCustomerId));
            var when = VnDateTimeHelper.NowVn.ToString("dd/MM/yyyy HH:mm:ss");

            Run(c, @"INSERT INTO v7_orders(code,order_kind,customer_id,seller_id,seller_record_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,
                contact_name,customer_phone,sale_source,duration_months,deduct_stock,no_install_fee,source,status,warehouse_id,installer,installer_employee_id,
                install_address,install_at,notes,collect_on_delivery,consignment_holder_type,consignment_supplier_id)
                VALUES(lower(hex(randomblob(16))),'CONSIGNMENT',$c,$actor,$sellerRec,$p,$qty,$price,$cost,
                $contact,$phone,$src,$dur,1,$noInst,$source,'DISPATCHED',$w,$inst,$emp,
                $addr,$at,$notes,0,$hType,$supId)",
                ("$c", effCustomerId), ("$actor", actor), ("$sellerRec", resolvedSellerId), ("$p", primaryProd),
                ("$qty", totalQty), ("$price", totalPrice), ("$cost", totalCost),
                ("$contact", contact), ("$phone", phone), ("$src", src), ("$dur", dur),
                ("$noInst", noInstallFee ? 1 : 0), ("$source", isPartnerSource ? "PARTNER" : "INTERNAL"),
                ("$w", effWh), ("$inst", installerField), ("$emp", effEmpId),
                ("$addr", addr), ("$at", when), ("$notes", (notes ?? "").Trim()),
                ("$hType", normHolderType), ("$supId", effSupId));
            var ordId = Scalar(c, "SELECT last_insert_rowid()");
            var ordCode = $"KG7-{ordId:000000}";
            Run(c, "UPDATE v7_orders SET code=$code WHERE id=$id", ("$code", ordCode), ("$id", ordId));

            long? invTxId = null;
            var moveMode = normHolderType == "TECHNICIAN" ? "TECH_OUT" : "CONSIGN_OUT";
            var pickedUnitIds = new HashSet<long>();
            var assignedImeis = new List<string>();
            int consignedCount = 0;

            foreach (var ln in expandedLines)
            {
                if (ln.IsSerialized)
                {
                    long uid = 0;
                    string unitImei = "";
                    long actualProdId = ln.ProductId;

                    if (!string.IsNullOrWhiteSpace(ln.RequestedImei))
                    {
                        var foundId = Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE UPPER(TRIM(imei))=UPPER($i) AND deleted_at IS NULL LIMIT 1), 0)", ("$i", ln.RequestedImei));
                        if (foundId > 0)
                        {
                            ReclaimAnonymouslyHeldStockUnitIfNeeded(c, foundId, effWh, actor);
                            var curSt = Str(c, "SELECT status FROM stock_units WHERE id=$id", ("$id", foundId));
                            if (curSt != "IN_STOCK")
                                throw new InvalidOperationException($"Mã IMEI '{ln.RequestedImei}' hiện đang ở trạng thái '{VnLabels.StockStatus(curSt)}', không còn sẵn trong Kho khả dụng để xuất ký gửi.");
                            uid = foundId;
                            unitImei = Str(c, "SELECT imei FROM stock_units WHERE id=$id", ("$id", uid));
                            actualProdId = Scalar(c, "SELECT product_id FROM stock_units WHERE id=$id", ("$id", uid));
                        }
                        else
                        {
                            // Kế toán có nhập theo số lượng (KHO-%) trong kho -> gán IMEI thực vào slot KHO-% rồi xuất ký gửi
                            var lnSku = Str(c, "SELECT UPPER(COALESCE(sku,'')) FROM products WHERE id=$p", ("$p", ln.ProductId));
                            var sp19 = lnSku == "DX00002"
                                ? Scalar(c, "SELECT COALESCE((SELECT id FROM products WHERE UPPER(sku)='SP000019' AND deleted_at IS NULL LIMIT 1), 0)")
                                : 0;
                            uid = Scalar(c, @"SELECT COALESCE((SELECT u.id FROM stock_units u
                                WHERE (u.product_id=$p OR ($sp19>0 AND u.product_id=$sp19))
                                  AND u.imei LIKE 'KHO-%' AND u.status='IN_STOCK' AND u.deleted_at IS NULL
                                ORDER BY CASE WHEN u.product_id=$p THEN 0 ELSE 1 END,
                                         CASE WHEN u.warehouse_id=$w THEN 0 ELSE 1 END,
                                         u.id DESC LIMIT 1), 0)",
                                ("$p", ln.ProductId), ("$sp19", sp19), ("$w", effWh));
                            if (uid <= 0)
                                throw new InvalidOperationException($"Mã IMEI '{ln.RequestedImei}' chưa được nhập vào Kho khả dụng. Vui lòng nhập kho trước khi xuất ký gửi.");
                            Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE UPPER(TRIM(imei))=UPPER($i) AND id<>$uid AND deleted_at IS NOT NULL",
                                ("$i", ln.RequestedImei), ("$uid", uid));
                            Run(c, "UPDATE stock_units SET imei=$i WHERE id=$uid", ("$i", ln.RequestedImei), ("$uid", uid));
                            unitImei = ln.RequestedImei;
                            actualProdId = Scalar(c, "SELECT product_id FROM stock_units WHERE id=$id", ("$id", uid));
                        }
                    }
                    else
                    {
                        var lnSku = Str(c, "SELECT UPPER(COALESCE(sku,'')) FROM products WHERE id=$p", ("$p", ln.ProductId));
                        var sp19 = lnSku == "DX00002"
                            ? Scalar(c, "SELECT COALESCE((SELECT id FROM products WHERE UPPER(sku)='SP000019' AND deleted_at IS NULL LIMIT 1), 0)")
                            : 0;
                        using var uq = Cmd(c, @"SELECT u.id, u.imei, u.product_id FROM stock_units u
                            WHERE (u.product_id=$p OR ($sp19>0 AND u.product_id=$sp19))
                              AND u.status='IN_STOCK' AND u.deleted_at IS NULL
                            ORDER BY CASE WHEN u.product_id=$p THEN 0 ELSE 1 END,
                                     CASE WHEN u.warehouse_id=$w THEN 0 ELSE 1 END,
                                     CASE WHEN u.imei LIKE 'KHO-%' THEN 0 ELSE 1 END,
                                     u.id ASC",
                            ("$p", ln.ProductId), ("$sp19", sp19), ("$w", effWh));
                        using var ur = uq.ExecuteReader();
                        while (ur.Read())
                        {
                            var candId = ur.GetInt64(0);
                            if (pickedUnitIds.Contains(candId)) continue;
                            uid = candId;
                            unitImei = ur.GetString(1);
                            actualProdId = ur.GetInt64(2);
                            break;
                        }
                        ur.Close();
                        if (uid <= 0)
                            throw new InvalidOperationException($"Sản phẩm '{ln.ProductName}' không đủ tồn kho khả dụng (IN_STOCK) để xuất ký gửi.");
                    }

                    pickedUnitIds.Add(uid);
                    assignedImeis.Add(unitImei);

                    if (!invTxId.HasValue)
                    {
                        var txCode = "KG-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
                        Run(c, @"INSERT INTO inventory_transactions(code,movement_type,warehouse_id,customer_id,employee_id,actor_user_id,notes)
                            VALUES($code,$mode,$w,$cust,$emp,$actor,$notes)",
                            ("$code", txCode), ("$mode", moveMode), ("$w", effWh),
                            ("$cust", normHolderType == "TECHNICIAN" ? null : effCustomerId),
                            ("$emp", normHolderType == "TECHNICIAN" ? effEmpId : null),
                            ("$actor", actor),
                            ("$notes", $"Xuất ký gửi theo đơn {ordCode} — Người giữ: {holderLabel}"));
                        invTxId = Scalar(c, "SELECT last_insert_rowid()");
                    }

                    Run(c, "INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd) VALUES($t,$s,$p,$cost)",
                        ("$t", invTxId.Value), ("$s", uid), ("$p", actualProdId), ("$cost", ln.UnitCost));

                    var nextUnitStatus = normHolderType == "TECHNICIAN" ? "TECHNICIAN" : "CONSIGNED";
                    Run(c, @"UPDATE stock_units
                        SET status=$st,
                            warehouse_id=NULL,
                            customer_id=$cust,
                            employee_id=$emp,
                            consigned_order_id=$ord,
                            consigned_holder_type=$hType,
                            consigned_supplier_id=$sup,
                            consigned_holder_name=$hName,
                            updated_at=CURRENT_TIMESTAMP
                        WHERE id=$uid AND status='IN_STOCK'",
                        ("$st", nextUnitStatus),
                        ("$cust", normHolderType == "TECHNICIAN" ? null : effCustomerId),
                        ("$emp", normHolderType == "TECHNICIAN" ? effEmpId : null),
                        ("$ord", ordId),
                        ("$hType", normHolderType),
                        ("$sup", effSupId),
                        ("$hName", holderLabel),
                        ("$uid", uid));
                    if (Scalar(c, "SELECT changes()") != 1)
                        throw new InvalidOperationException($"Không thể chuyển trạng thái ký gửi cho thiết bị '{unitImei}'.");

                    // Đơn ký gửi chỉ giữ suất theo Số lượng (không gắn chết / không hiển thị sẵn mã IMEI khi đang HELD)
                    Run(c, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,imei,stock_unit_id,consignment_line_status)
                        VALUES($o,$p,1,$price,$cost,NULL,$sid,'HELD')",
                        ("$o", ordId), ("$p", actualProdId), ("$price", ln.UnitPrice), ("$cost", ln.UnitCost),
                        ("$sid", uid));
                    consignedCount++;
                }
                else if (ln.ProductKind == "GOODS")
                {
                    var availBuckets = new List<(long WhId, long LocId, long Bal)>();
                    using (var bq = Cmd(c, @"
                        SELECT q.warehouse_id, q.location_id, COALESCE(SUM(q.delta_qty), 0) AS bal
                        FROM quantity_movements q
                        JOIN warehouses w ON w.id = q.warehouse_id
                        JOIN warehouse_locations l ON l.id = q.location_id
                        WHERE q.product_id = $p
                          AND q.deleted_at IS NULL
                          AND w.deleted_at IS NULL
                          AND l.deleted_at IS NULL
                        GROUP BY q.warehouse_id, q.location_id
                        HAVING COALESCE(SUM(q.delta_qty), 0) > 0
                        ORDER BY CASE WHEN q.warehouse_id = $w THEN 0 ELSE 1 END,
                                 COALESCE(SUM(q.delta_qty), 0) DESC,
                                 q.location_id ASC",
                        ("$p", ln.ProductId), ("$w", effWh)))
                    using (var br = bq.ExecuteReader())
                    {
                        while (br.Read())
                            availBuckets.Add((br.GetInt64(0), br.GetInt64(1), br.GetInt64(2)));
                    }

                    var totalAvail = availBuckets.Sum(x => x.Bal);
                    if (totalAvail < ln.Qty)
                        throw new InvalidOperationException($"Sản phẩm '{ln.ProductName}' không đủ tồn khả dụng để ký gửi (Tồn khả dụng: {totalAvail}, Cần ký gửi: {ln.Qty}).");

                    var remToDeduct = ln.Qty;
                    long firstActualWh = 0;
                    foreach (var bucket in availBuckets)
                    {
                        if (remToDeduct <= 0) break;
                        var take = Math.Min(remToDeduct, bucket.Bal);
                        if (take <= 0) continue;
                        if (firstActualWh == 0) firstActualWh = bucket.WhId;

                        Run(c, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,ref_type,ref_id,note,actor_user_id)
                            VALUES('QKG-'||lower(hex(randomblob(8))),$p,$w,$l,$d,'ISSUE','V7_CONSIGN_OUT',$o,$note,$u)",
                            ("$p", ln.ProductId), ("$w", bucket.WhId), ("$l", bucket.LocId), ("$d", -take), ("$o", ordId),
                            ("$note", $"Xuất ký gửi theo đơn {ordCode} ({holderLabel})"), ("$u", actor));
                        remToDeduct -= take;
                    }

                    // Nếu kho chọn ban đầu không có hàng và hệ thống tự rút từ kho thực tế có tồn (VD: KHO-TNM), đồng bộ lại kho xuất trên đơn KG7
                    if (firstActualWh > 0 && firstActualWh != effWh && !availBuckets.Any(b => b.WhId == effWh))
                    {
                        effWh = firstActualWh;
                        Run(c, "UPDATE v7_orders SET warehouse_id=$w WHERE id=$id", ("$w", effWh), ("$id", ordId));
                    }

                    Run(c, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,consignment_line_status)
                        VALUES($o,$p,$q,$price,$cost,'HELD')",
                        ("$o", ordId), ("$p", ln.ProductId), ("$q", ln.Qty), ("$price", ln.UnitPrice), ("$cost", ln.UnitCost));
                    consignedCount += (int)ln.Qty;
                }
            }

            Event(c, ordId, actor, "CONSIGNMENT_CREATED");
            return (ordId, ordCode, consignedCount);
        });

        DemoDb.NotifyDevicesChanged();
        return res;
    }

    /// <summary>
    /// Báo lắp đặt / Nghiệm thu từng đợt thiết bị từ Đơn ký gửi (KG7):
    /// Tự động tách ra 1 Đơn hoàn thành (SO7 / TM7) cho đúng số lượng thiết bị thực lắp,
    /// chuyển thiết bị từ Ký gửi -> Đã lắp đặt, kích hoạt thuê bao và CHỈ ghi nhận Công nợ SALE cho số thực lắp.
    /// </summary>
    public (long ChildOrderId, string ChildOrderCode, int ConsumedCount, long RemainingHeldCount, long BilledAmountVnd) ConsumeConsignmentBatch(
        long actor,
        long consignmentOrderId,
        IReadOnlyList<V7ConsignmentConsumeDraft> consumeItems,
        long? targetCustomerId = null,
        string consumeOrderKind = "INSTALL",
        string? activatedDate = null,
        long? durationMonthsOverride = null,
        long? sellerRecordId = null,
        string? saleSource = null,
        bool? noInstallFeeOverride = null,
        string? contactName = null,
        string? customerPhone = null,
        string? installAddress = null,
        string? notes = null,
        bool cod = false)
    {
        if (consumeItems is null || consumeItems.Count == 0)
            throw new InvalidOperationException("Vui lòng chọn ít nhất 1 thiết bị ký gửi đã lắp đặt để nghiệm thu.");

        var normChildKind = string.Equals((consumeOrderKind ?? "").Trim(), "COMMERCIAL", StringComparison.OrdinalIgnoreCase)
            ? "COMMERCIAL"
            : "INSTALL";

        long childOrderId = 0;
        var prepared = Tx(actor, c =>
        {
            Role(c, actor, "SELLER", "CSKH", "MANAGER", "ADMIN", "ACCOUNTANT", "WAREHOUSE");

            using var oq = Cmd(c, @"SELECT code, COALESCE(order_kind,''), status, customer_id, COALESCE(warehouse_id,0),
                source, COALESCE(installer,''), installer_employee_id, COALESCE(duration_months,12),
                COALESCE(no_install_fee,0), COALESCE(seller_record_id,0), COALESCE(sale_source,''),
                COALESCE(contact_name,''), COALESCE(customer_phone,''), COALESCE(install_address,''),
                COALESCE(consignment_holder_type,'CUSTOMER')
                FROM v7_orders WHERE id=$id AND deleted_at IS NULL", ("$id", consignmentOrderId));
            using var or = oq.ExecuteReader();
            if (!or.Read()) throw new InvalidOperationException("Không tìm thấy Đơn ký gửi.");
            var kgCode = or.GetString(0);
            var kgKind = or.GetString(1);
            var kgStatus = or.GetString(2);
            var kgCustId = or.GetInt64(3);
            var kgWhId = or.GetInt64(4);
            var kgSource = or.GetString(5);
            var kgInstaller = or.GetString(6);
            long? kgEmpId = or.IsDBNull(7) ? null : or.GetInt64(7);
            var kgDur = or.GetInt64(8) > 0 ? or.GetInt64(8) : 12;
            var kgNoInst = or.GetInt64(9) == 1;
            long? kgSellerRec = or.GetInt64(10) > 0 ? or.GetInt64(10) : null;
            var kgSaleSrc = or.GetString(11);
            var kgContact = or.GetString(12);
            var kgPhone = or.GetString(13);
            var kgAddr = or.GetString(14);
            var kgHolderType = or.GetString(15);
            or.Close();

            if (!string.Equals(kgKind, "CONSIGNMENT", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Đơn {kgCode} không phải là Đơn ký gửi.");
            if (kgStatus is "CANCELLED" or "COMPLETED")
                throw new InvalidOperationException($"Đơn ký gửi {kgCode} đã kết thúc ({kgStatus}), không còn thiết bị chờ nghiệm thu.");

            var effCustId = targetCustomerId is > 0 ? targetCustomerId.Value : kgCustId;
            var custCode = Str(c, "SELECT COALESCE(code,'') FROM customers WHERE id=$id AND deleted_at IS NULL", ("$id", effCustId));
            if (string.IsNullOrWhiteSpace(custCode))
                throw new InvalidOperationException("Vui lòng chọn Khách hàng / Đơn vị nghiệm thu hợp lệ.");
            if (string.Equals(custCode, "KH_KYGUI_NOIBO", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Đơn ký gửi này giao cho Kỹ thuật / Đối tác giữ chung. Khi báo lắp đặt, vui lòng chọn Đơn vị / Khách hàng lắp thực tế để ghi nhận công nợ chính xác.");

            var effDur = durationMonthsOverride is > 0 ? durationMonthsOverride.Value : kgDur;
            var effNoInst = normChildKind == "COMMERCIAL" || (noInstallFeeOverride ?? kgNoInst);
            var seenImeis = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var resolved = new List<(
                long KgLineId,
                long ProductId,
                bool IsSerialized,
                long HeldQty,
                long ConsumeQty,
                long UnitPrice,
                long StockUnitId,
                string EffectiveImei,
                string PlateNo,
                string VinNo)>();

            foreach (var item in consumeItems)
            {
                if (item.Quantity <= 0) continue;
                using var lq = Cmd(c, @"SELECT l.product_id, p.is_serialized, l.quantity, l.unit_price_vnd,
                    COALESCE(l.stock_unit_id,0), COALESCE(u.imei, ''), COALESCE(l.consignment_line_status,'HELD'), p.name
                    FROM v7_order_lines l
                    JOIN products p ON p.id=l.product_id
                    LEFT JOIN stock_units u ON u.id=l.stock_unit_id
                    WHERE l.id=$lid AND l.order_id=$o AND l.deleted_at IS NULL",
                    ("$lid", item.ConsignmentLineId), ("$o", consignmentOrderId));
                using var lr = lq.ExecuteReader();
                if (!lr.Read())
                    throw new InvalidOperationException($"Không tìm thấy dòng thiết bị #{item.ConsignmentLineId} trên đơn {kgCode}.");
                var prodId = lr.GetInt64(0);
                var isSer = lr.GetInt64(1) == 1;
                var heldQty = lr.GetInt64(2);
                var kgLinePrice = lr.GetInt64(3);
                var sid = lr.GetInt64(4);
                var curUnitImei = lr.GetString(5).Trim();
                var lineSt = lr.GetString(6);
                var prodName = lr.GetString(7);
                lr.Close();

                if (!string.IsNullOrWhiteSpace(lineSt) && lineSt != "HELD")
                    throw new InvalidOperationException($"Dòng sản phẩm '{prodName}' (#{item.ConsignmentLineId}) đã được xử lý trước đó ({lineSt}).");

                var reqQty = isSer ? 1 : item.Quantity;
                if (reqQty > heldQty)
                    throw new InvalidOperationException($"Số lượng nghiệm thu ({reqQty}) vượt quá số lượng đang giữ ({heldQty}) của '{prodName}'.");

                long effPrice;
                if (item.CustomUnitPrice is >= 0)
                {
                    effPrice = item.CustomUnitPrice.Value;
                }
                else if (effCustId != kgCustId || kgLinePrice <= 0)
                {
                    effPrice = QuoteOrderPrice(c, effCustId, prodId, includeInstallPrice: !effNoInst, durationMonths: effDur).Price;
                }
                else
                {
                    effPrice = kgLinePrice;
                }

                // Ký gửi không gán sẵn IMEI: chỉ lấy mã IMEI thực tế người dùng nhập khi nghiệm thu (nếu để trống -> hoàn thành dạng Chờ nhập bổ sung IMEI sau giống Đơn lắp đặt SO7)
                var effImei = (item.Imei ?? "").Trim().ToUpperInvariant();

                if (isSer && !string.IsNullOrWhiteSpace(effImei))
                {
                    if (effImei.StartsWith("KHO-", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Mã '{effImei}' là mã suất kho nội bộ. Vui lòng nhập số IMEI thực tế đã lắp cho '{prodName}' hoặc để trống để bổ sung sau.");
                    if (!seenImeis.Add(effImei))
                        throw new InvalidOperationException($"Mã IMEI '{effImei}' bị nhập trùng trong cùng đợt nghiệm thu.");
                    ValidateImeiNotActiveOrPendingOnOtherOrder(c, effImei, consignmentOrderId);

                    if (sid > 0 && !string.Equals(effImei, curUnitImei, StringComparison.OrdinalIgnoreCase))
                    {
                        var otherUid = Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE UPPER(TRIM(imei))=UPPER($i) AND id<>$sid AND deleted_at IS NULL LIMIT 1), 0)",
                            ("$i", effImei), ("$sid", sid));
                        if (otherUid > 0)
                        {
                            ReclaimAnonymouslyHeldStockUnitIfNeeded(c, otherUid, kgWhId, actor, seenImeis, keepConsignmentOrderId: consignmentOrderId);
                            var otherSt = Str(c, "SELECT status FROM stock_units WHERE id=$id", ("$id", otherUid));
                            if (otherSt is not ("IN_STOCK" or "CONSIGNED" or "TECHNICIAN"))
                                throw new InvalidOperationException($"Mã IMEI '{effImei}' hiện đã lắp đặt ở đơn khác ({VnLabels.StockStatus(otherSt)}).");

                            var otherKgLine = Scalar(c, @"SELECT COALESCE((SELECT id FROM v7_order_lines
                                WHERE order_id=$o AND stock_unit_id=$ouid AND deleted_at IS NULL AND COALESCE(consignment_line_status,'HELD') IN ('','HELD') LIMIT 1), 0)",
                                ("$o", consignmentOrderId), ("$ouid", otherUid));
                            if (otherKgLine > 0 && otherKgLine != item.ConsignmentLineId)
                            {
                                // Hoán đổi 2 suất đang giữ ngay trong cùng đơn ký gửi KG7 (giữ dòng HELD còn lại imei=NULL sạch sẽ)
                                Run(c, "UPDATE v7_order_lines SET stock_unit_id=$sid, imei=NULL WHERE id=$olid",
                                    ("$sid", sid), ("$olid", otherKgLine));
                                Run(c, "UPDATE v7_order_lines SET stock_unit_id=$ouid WHERE id=$lid",
                                    ("$ouid", otherUid), ("$lid", item.ConsignmentLineId));
                                sid = otherUid;
                            }
                            else if (otherSt == "IN_STOCK")
                            {
                                // Trả slot giữ chỗ tạm về IN_STOCK và rút đúng IMEI thực tế vừa lắp
                                var defWh = kgWhId > 0 ? kgWhId : Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");
                                var curHolderType = Str(c, "SELECT COALESCE(consigned_holder_type,'') FROM stock_units WHERE id=$id", ("$id", sid));
                                var curHolderName = Str(c, "SELECT COALESCE(consigned_holder_name,'') FROM stock_units WHERE id=$id", ("$id", sid));
                                var curSupId = Scalar(c, "SELECT COALESCE(consigned_supplier_id,0) FROM stock_units WHERE id=$id", ("$id", sid));
                                var curUnitSt = Str(c, "SELECT status FROM stock_units WHERE id=$id", ("$id", sid));
                                Run(c, @"UPDATE stock_units SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL,
                                    consigned_order_id=NULL, consigned_holder_type='', consigned_supplier_id=NULL, consigned_holder_name='', updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                                    ("$w", defWh), ("$sid", sid));
                                Run(c, @"UPDATE stock_units SET status=$st, warehouse_id=NULL,
                                    customer_id=$cust, employee_id=$emp, consigned_order_id=$ord,
                                    consigned_holder_type=$ht, consigned_supplier_id=$sup, consigned_holder_name=$hn, updated_at=CURRENT_TIMESTAMP WHERE id=$ouid",
                                    ("$st", curUnitSt),
                                    ("$cust", curUnitSt == "TECHNICIAN" ? null : kgCustId),
                                    ("$emp", curUnitSt == "TECHNICIAN" ? kgEmpId : null),
                                    ("$ord", consignmentOrderId),
                                    ("$ht", curHolderType),
                                    ("$sup", curSupId > 0 ? curSupId : null),
                                    ("$hn", curHolderName),
                                    ("$ouid", otherUid));
                                Run(c, @"UPDATE inventory_transaction_lines SET stock_unit_id=$ouid
                                    WHERE stock_unit_id=$sid AND deleted_at IS NULL
                                      AND transaction_id IN (SELECT id FROM inventory_transactions WHERE movement_type IN ('CONSIGN_OUT','TECH_OUT'))
                                      AND NOT EXISTS (SELECT 1 FROM inventory_transaction_lines x WHERE x.transaction_id=inventory_transaction_lines.transaction_id AND x.stock_unit_id=$ouid)",
                                    ("$ouid", otherUid), ("$sid", sid));
                                Run(c, "UPDATE v7_order_lines SET stock_unit_id=$ouid WHERE id=$lid",
                                    ("$ouid", otherUid), ("$lid", item.ConsignmentLineId));
                                sid = otherUid;
                            }
                            else
                            {
                                // otherUid đang nằm ở 1 dòng HELD ẩn danh của đơn KG7 khác khi IN_STOCK = 0 -> hoán đổi suất giữ chỗ để không làm hụt số lượng đơn KG7 kia
                                var extKgLine = Scalar(c, @"SELECT COALESCE((SELECT id FROM v7_order_lines
                                    WHERE order_id<>$o AND stock_unit_id=$ouid AND deleted_at IS NULL AND COALESCE(consignment_line_status,'HELD') IN ('','HELD') LIMIT 1), 0)",
                                    ("$o", consignmentOrderId), ("$ouid", otherUid));
                                if (extKgLine > 0)
                                {
                                    using var ehq = Cmd(c, "SELECT status, customer_id, employee_id, consigned_order_id, COALESCE(consigned_holder_type,''), consigned_supplier_id, COALESCE(consigned_holder_name,'') FROM stock_units WHERE id=$id", ("$id", otherUid));
                                    using var ehr = ehq.ExecuteReader();
                                    if (ehr.Read())
                                    {
                                        var eSt = ehr.GetString(0);
                                        object eCust = ehr.IsDBNull(1) ? DBNull.Value : ehr.GetInt64(1);
                                        object eEmp = ehr.IsDBNull(2) ? DBNull.Value : ehr.GetInt64(2);
                                        object eOrd = ehr.IsDBNull(3) ? DBNull.Value : ehr.GetInt64(3);
                                        var eType = ehr.GetString(4);
                                        object eSup = ehr.IsDBNull(5) ? DBNull.Value : ehr.GetInt64(5);
                                        var eName = ehr.GetString(6);
                                        ehr.Close();

                                        var myHolderType = Str(c, "SELECT COALESCE(consigned_holder_type,'') FROM stock_units WHERE id=$id", ("$id", sid));
                                        var myHolderName = Str(c, "SELECT COALESCE(consigned_holder_name,'') FROM stock_units WHERE id=$id", ("$id", sid));
                                        var mySupId = Scalar(c, "SELECT COALESCE(consigned_supplier_id,0) FROM stock_units WHERE id=$id", ("$id", sid));
                                        var myUnitSt = Str(c, "SELECT status FROM stock_units WHERE id=$id", ("$id", sid));

                                        Run(c, @"UPDATE stock_units SET status=$st, warehouse_id=NULL, customer_id=$cust, employee_id=$emp,
                                            consigned_order_id=$ord, consigned_holder_type=$ht, consigned_supplier_id=$sup, consigned_holder_name=$hn, updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                                            ("$st", eSt), ("$cust", eCust), ("$emp", eEmp), ("$ord", eOrd), ("$ht", eType), ("$sup", eSup), ("$hn", eName), ("$sid", sid));
                                        Run(c, "UPDATE v7_order_lines SET stock_unit_id=$sid, imei=NULL WHERE id=$elid", ("$sid", sid), ("$elid", extKgLine));

                                        Run(c, @"UPDATE stock_units SET status=$st, warehouse_id=NULL, customer_id=$cust, employee_id=$emp,
                                            consigned_order_id=$ord, consigned_holder_type=$ht, consigned_supplier_id=$sup, consigned_holder_name=$hn, updated_at=CURRENT_TIMESTAMP WHERE id=$ouid",
                                            ("$st", myUnitSt), ("$cust", myUnitSt == "TECHNICIAN" ? null : kgCustId), ("$emp", myUnitSt == "TECHNICIAN" ? kgEmpId : null),
                                            ("$ord", consignmentOrderId), ("$ht", myHolderType), ("$sup", mySupId > 0 ? mySupId : null), ("$hn", myHolderName), ("$ouid", otherUid));
                                        Run(c, "UPDATE v7_order_lines SET stock_unit_id=$ouid WHERE id=$lid", ("$ouid", otherUid), ("$lid", item.ConsignmentLineId));
                                    }
                                }
                                sid = otherUid;
                            }
                        }
                        else if (curUnitImei.StartsWith("KHO-", StringComparison.OrdinalIgnoreCase))
                        {
                            Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE UPPER(TRIM(imei))=UPPER($i) AND id<>$sid AND deleted_at IS NOT NULL",
                                ("$i", effImei), ("$sid", sid));
                            Run(c, "UPDATE stock_units SET imei=$i, updated_at=CURRENT_TIMESTAMP WHERE id=$sid", ("$i", effImei), ("$sid", sid));
                        }
                        else
                        {
                            var khoSlotId = Scalar(c, @"SELECT COALESCE((SELECT id FROM stock_units
                                WHERE product_id=$p AND imei LIKE 'KHO-%' AND status='IN_STOCK' AND deleted_at IS NULL
                                ORDER BY CASE WHEN warehouse_id=$w THEN 0 ELSE 1 END, id DESC LIMIT 1), 0)",
                                ("$p", prodId), ("$w", kgWhId));
                            if (khoSlotId > 0)
                            {
                                var defWh = kgWhId > 0 ? kgWhId : Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");
                                var curHolderType = Str(c, "SELECT COALESCE(consigned_holder_type,'') FROM stock_units WHERE id=$id", ("$id", sid));
                                var curHolderName = Str(c, "SELECT COALESCE(consigned_holder_name,'') FROM stock_units WHERE id=$id", ("$id", sid));
                                var curSupId = Scalar(c, "SELECT COALESCE(consigned_supplier_id,0) FROM stock_units WHERE id=$id", ("$id", sid));
                                var curUnitSt = Str(c, "SELECT status FROM stock_units WHERE id=$id", ("$id", sid));

                                Run(c, @"UPDATE stock_units SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL,
                                    consigned_order_id=NULL, consigned_holder_type='', consigned_supplier_id=NULL, consigned_holder_name='', updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                                    ("$w", defWh), ("$sid", sid));
                                Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE UPPER(TRIM(imei))=UPPER($i) AND id<>$kid AND deleted_at IS NOT NULL",
                                    ("$i", effImei), ("$kid", khoSlotId));
                                Run(c, @"UPDATE stock_units SET imei=$i, status=$st, warehouse_id=NULL,
                                    customer_id=$cust, employee_id=$emp, consigned_order_id=$ord,
                                    consigned_holder_type=$ht, consigned_supplier_id=$sup, consigned_holder_name=$hn, updated_at=CURRENT_TIMESTAMP WHERE id=$kid",
                                    ("$i", effImei), ("$st", curUnitSt),
                                    ("$cust", curUnitSt == "TECHNICIAN" ? null : kgCustId),
                                    ("$emp", curUnitSt == "TECHNICIAN" ? kgEmpId : null),
                                    ("$ord", consignmentOrderId), ("$ht", curHolderType),
                                    ("$sup", curSupId > 0 ? curSupId : null), ("$hn", curHolderName), ("$kid", khoSlotId));
                                Run(c, "UPDATE v7_order_lines SET stock_unit_id=$kid WHERE id=$lid", ("$kid", khoSlotId), ("$lid", item.ConsignmentLineId));
                                sid = khoSlotId;
                            }
                            else
                            {
                                throw new InvalidOperationException($"Mã IMEI '{effImei}' không tồn tại trong Kho hoặc danh sách Ký gửi. Vui lòng kiểm tra lại số IMEI.");
                            }
                        }
                    }
                }

                resolved.Add((
                    item.ConsignmentLineId,
                    prodId,
                    isSer,
                    heldQty,
                    reqQty,
                    effPrice,
                    sid,
                    isSer ? effImei : "",
                    (item.PlateNo ?? "").Trim(),
                    (item.VinNo ?? "").Trim()));
            }

            if (resolved.Count == 0)
                throw new InvalidOperationException("Không có dòng thiết bị hợp lệ nào để nghiệm thu.");

            var effSellerId = sellerRecordId is > 0 ? sellerRecordId : kgSellerRec;
            var effSaleSrc = !string.IsNullOrWhiteSpace(saleSource) ? saleSource : kgSaleSrc;
            var effContact = !string.IsNullOrWhiteSpace(contactName) ? contactName!.Trim() : kgContact;
            var effPhone = !string.IsNullOrWhiteSpace(customerPhone) ? customerPhone!.Trim() : (effCustId == kgCustId ? kgPhone : "");
            var effAddr = !string.IsNullOrWhiteSpace(installAddress) ? installAddress!.Trim() : (effCustId == kgCustId ? kgAddr : "");
            var batchNote = string.IsNullOrWhiteSpace(notes)
                ? $"Nghiệm thu lắp đặt từ Đơn ký gửi {kgCode}"
                : $"[Từ {kgCode}] {notes.Trim()}";
            var isPartner = kgHolderType is "SUPPLIER" or "PARTNER" || kgSource == "PARTNER";
            var effInstaller = isPartner
                ? (!string.IsNullOrWhiteSpace(kgInstaller) ? kgInstaller : "Đối tác / NCC ký gửi")
                : (kgHolderType == "TECHNICIAN" && !string.IsNullOrWhiteSpace(kgInstaller) ? kgInstaller : "Lắp từ hàng ký gửi");

            return (
                KgCode: kgCode,
                KgWhId: kgWhId,
                EffCustId: effCustId,
                EffDur: effDur,
                EffNoInst: effNoInst,
                EffSellerId: effSellerId,
                EffSaleSrc: effSaleSrc,
                EffContact: effContact,
                EffPhone: effPhone,
                EffAddr: effAddr,
                BatchNote: batchNote,
                IsPartner: isPartner,
                EffInstaller: effInstaller,
                KgEmpId: kgHolderType == "TECHNICIAN" ? kgEmpId : null,
                Resolved: resolved);
        });

        // Tạo đơn con nghiệm thu (SO7 / TM7)
        // Đối với hàng số lượng đã trừ kho từ lúc xuất ký gửi (V7_CONSIGN_OUT), đơn con không trừ kho số lượng lần 2; đối với hàng IMEI thì Complete sẽ chuyển CONSIGNED/TECHNICIAN -> INSTALLED chuẩn xác!
        var hasSerialized = prepared.Resolved.Any(x => x.IsSerialized);
        var drafts = prepared.Resolved.Select(x => new V7OrderLineDraft(
            x.ProductId,
            x.ConsumeQty,
            CustomUnitPrice: x.UnitPrice,
            Imei: x.IsSerialized && !string.IsNullOrWhiteSpace(x.EffectiveImei) ? x.EffectiveImei : null,
            PlateNo: x.PlateNo,
            VinNo: x.VinNo,
            ReservedStockUnitId: x.IsSerialized && x.StockUnitId > 0 ? x.StockUnitId : null)).ToList();

        childOrderId = CreateMulti(
            actor: actor,
            customer: prepared.EffCustId,
            items: drafts,
            address: prepared.EffAddr,
            notes: prepared.BatchNote,
            cod: cod,
            customerPhone: prepared.EffPhone,
            installAt: null,
            saleSource: prepared.EffSaleSrc,
            contactName: prepared.EffContact,
            durationMonths: prepared.EffDur,
            warehouseId: prepared.KgWhId > 0 ? prepared.KgWhId : null,
            partner: prepared.IsPartner,
            installer: prepared.EffInstaller,
            installerEmployeeId: prepared.KgEmpId,
            deductStock: hasSerialized,
            sellerRecordId: prepared.EffSellerId,
            noInstallFee: prepared.EffNoInst,
            orderKind: normChildKind,
            completeImmediately: true,
            activatedDate: activatedDate,
            parentConsignmentOrderId: consignmentOrderId);

        var summary = Tx(actor, c =>
        {
            using (AuditRuntime.AllowCompletedOrderSync())
            {
                foreach (var rItem in prepared.Resolved)
                {
                    if (rItem.IsSerialized)
                    {
                        MarkConsignmentUnitInstalled(c, consignmentOrderId, rItem.StockUnitId, childOrderId, rItem.EffectiveImei, rItem.PlateNo, rItem.VinNo, rItem.KgLineId);
                    }
                    else
                    {
                        if (rItem.ConsumeQty < rItem.HeldQty)
                        {
                            var remQty = rItem.HeldQty - rItem.ConsumeQty;
                            var origCost = Scalar(c, "SELECT COALESCE(unit_cost_snapshot_vnd,0) FROM v7_order_lines WHERE id=$lid", ("$lid", rItem.KgLineId));
                            var origPrice = Scalar(c, "SELECT COALESCE(unit_price_vnd,0) FROM v7_order_lines WHERE id=$lid", ("$lid", rItem.KgLineId));
                            Run(c, @"UPDATE v7_order_lines
                                SET quantity=$cq, consignment_line_status='INSTALLED', consumed_by_order_id=$child
                                WHERE id=$lid",
                                ("$cq", rItem.ConsumeQty), ("$child", childOrderId), ("$lid", rItem.KgLineId));
                            Run(c, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,consignment_line_status)
                                VALUES($o,$p,$rq,$price,$cost,'HELD')",
                                ("$o", consignmentOrderId), ("$p", rItem.ProductId), ("$rq", remQty), ("$price", origPrice), ("$cost", origCost));
                        }
                        else
                        {
                            Run(c, "UPDATE v7_order_lines SET consignment_line_status='INSTALLED', consumed_by_order_id=$child WHERE id=$lid",
                                ("$child", childOrderId), ("$lid", rItem.KgLineId));
                        }
                    }
                }
                RefreshConsignmentOrderStatus(c, consignmentOrderId);
            }

            var childCode = Str(c, "SELECT code FROM v7_orders WHERE id=$id", ("$id", childOrderId));
            var billedAmt = Scalar(c, "SELECT COALESCE(unit_price_vnd,0) FROM v7_orders WHERE id=$id", ("$id", childOrderId));
            var remHeld = Scalar(c, "SELECT COALESCE(SUM(quantity),0) FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL AND COALESCE(consignment_line_status,'HELD') IN ('','HELD')", ("$o", consignmentOrderId));
            Event(c, consignmentOrderId, actor, $"CONSUMED_BATCH:{childCode}");
            return (childOrderId, childCode, (int)prepared.Resolved.Sum(x => x.ConsumeQty), remHeld, billedAmt);
        });

        DemoDb.NotifyDevicesChanged();
        return summary;
    }

    /// <summary>
    /// Thu hồi 1 phần hoặc toàn bộ thiết bị chưa lắp từ Đơn ký gửi (KG7) trả về lại Kho khả dụng (IN_STOCK).
    /// Tuyệt đối không ảnh hưởng đến các hóa đơn công nợ của các đợt đã lắp trước đó (0 ₫ phát sinh).
    /// </summary>
    public (int ReturnedCount, long RemainingHeldCount) ReturnConsignmentLines(
        long actor,
        long consignmentOrderId,
        IReadOnlyList<(long ConsignmentLineId, long Quantity)> returns,
        long? returnWarehouseId = null,
        string? notes = null)
    {
        if (returns is null || returns.Count == 0)
            throw new InvalidOperationException("Vui lòng chọn ít nhất 1 dòng thiết bị ký gửi cần thu hồi về kho.");

        var res = Tx(actor, c =>
        {
            Role(c, actor, "ADMIN", "MANAGER", "WAREHOUSE", "ACCOUNTANT", "CSKH");

            using var oq = Cmd(c, "SELECT code, COALESCE(order_kind,''), status, COALESCE(warehouse_id,0), COALESCE(consignment_holder_type,'CUSTOMER') FROM v7_orders WHERE id=$id AND deleted_at IS NULL", ("$id", consignmentOrderId));
            using var or = oq.ExecuteReader();
            if (!or.Read()) throw new InvalidOperationException("Không tìm thấy Đơn ký gửi.");
            var kgCode = or.GetString(0);
            var kgKind = or.GetString(1);
            var kgStatus = or.GetString(2);
            var kgWh = or.GetInt64(3);
            var holderType = or.GetString(4);
            or.Close();

            if (!string.Equals(kgKind, "CONSIGNMENT", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Đơn {kgCode} không phải là Đơn ký gửi.");
            if (kgStatus == "CANCELLED")
                throw new InvalidOperationException($"Đơn ký gửi {kgCode} đã hủy.");

            var effWh = (returnWarehouseId is > 0 && Scalar(c, "SELECT COUNT(*) FROM warehouses WHERE id=$w AND deleted_at IS NULL", ("$w", returnWarehouseId.Value)) > 0)
                ? returnWarehouseId.Value
                : (kgWh > 0 ? kgWh : Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id ASC LIMIT 1), 1)"));

            var nowDisp = VnDateTimeHelper.NowVn.ToString("dd/MM/yyyy HH:mm");
            var retMoveType = holderType == "TECHNICIAN" ? "TECH_RETURN" : "CONSIGN_RETURN";
            long? retTxId = null;
            int totalReturned = 0;

            using (AuditRuntime.AllowCompletedOrderSync())
            {
                foreach (var (lineId, qtyReq) in returns)
                {
                    if (qtyReq <= 0) continue;
                    using var lq = Cmd(c, @"SELECT l.product_id, p.is_serialized, l.quantity, l.unit_cost_snapshot_vnd,
                        COALESCE(l.stock_unit_id,0), COALESCE(l.consignment_line_status,'HELD'), p.name
                        FROM v7_order_lines l JOIN products p ON p.id=l.product_id
                        WHERE l.id=$lid AND l.order_id=$o AND l.deleted_at IS NULL",
                        ("$lid", lineId), ("$o", consignmentOrderId));
                    using var lr = lq.ExecuteReader();
                    if (!lr.Read()) continue;
                    var prodId = lr.GetInt64(0);
                    var isSer = lr.GetInt64(1) == 1;
                    var heldQty = lr.GetInt64(2);
                    var unitCost = lr.GetInt64(3);
                    var sid = lr.GetInt64(4);
                    var lineSt = lr.GetString(5);
                    var prodName = lr.GetString(6);
                    lr.Close();

                    if (!string.IsNullOrWhiteSpace(lineSt) && lineSt != "HELD")
                        throw new InvalidOperationException($"Thiết bị '{prodName}' (#{lineId}) không còn ở trạng thái Đang ký gửi ({lineSt}).");

                    if (isSer)
                    {
                        if (sid > 0)
                        {
                            var unitSt = Str(c, "SELECT status FROM stock_units WHERE id=$id", ("$id", sid));
                            if (unitSt is "INSTALLED")
                                throw new InvalidOperationException($"Thiết bị '{prodName}' đã được lắp đặt kích hoạt, không thể thu hồi dưới dạng hàng chưa lắp.");

                            if (!retTxId.HasValue)
                            {
                                var txCode = "THKG-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
                                var cleanNote = string.IsNullOrWhiteSpace(notes)
                                    ? $"Thu hồi thiết bị ký gửi từ đơn {kgCode} về kho"
                                    : $"Thu hồi ký gửi {kgCode}: {notes.Trim()}";
                                Run(c, "INSERT INTO inventory_transactions(code,movement_type,warehouse_id,actor_user_id,notes) VALUES($code,$mode,$w,$actor,$notes)",
                                    ("$code", txCode), ("$mode", retMoveType), ("$w", effWh), ("$actor", actor), ("$notes", cleanNote));
                                retTxId = Scalar(c, "SELECT last_insert_rowid()");
                            }

                            var suProdId = Scalar(c, "SELECT product_id FROM stock_units WHERE id=$id", ("$id", sid));
                            Run(c, "INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd) VALUES($t,$s,$p,$cost)",
                                ("$t", retTxId.Value), ("$s", sid), ("$p", suProdId), ("$cost", unitCost));

                            Run(c, @"UPDATE stock_units
                                SET status='IN_STOCK',
                                    warehouse_id=$w,
                                    customer_id=NULL,
                                    employee_id=NULL,
                                    consigned_order_id=NULL,
                                    consigned_holder_type='',
                                    consigned_supplier_id=NULL,
                                    consigned_holder_name='',
                                    updated_at=CURRENT_TIMESTAMP
                                WHERE id=$sid",
                                ("$w", effWh), ("$sid", sid));
                        }

                        Run(c, "UPDATE v7_order_lines SET consignment_line_status='RETURNED', returned_at=$at, returned_warehouse_id=$w WHERE id=$lid",
                            ("$at", nowDisp), ("$w", effWh), ("$lid", lineId));
                        totalReturned += 1;
                    }
                    else
                    {
                        var retQty = Math.Min(qtyReq, heldQty);
                        var locId = Scalar(c, "SELECT id FROM warehouse_locations WHERE warehouse_id=$w AND is_active=1 AND deleted_at IS NULL ORDER BY CASE WHEN code='MAIN' THEN 0 ELSE 1 END, id LIMIT 1", ("$w", effWh));
                        if (locId <= 0)
                        {
                            Run(c, "INSERT INTO warehouse_locations(warehouse_id,code,name) VALUES($w,'MAIN','Vị trí chính')", ("$w", effWh));
                            locId = Scalar(c, "SELECT last_insert_rowid()");
                        }
                        Run(c, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,ref_type,ref_id,note,actor_user_id)
                            VALUES('QTH-'||lower(hex(randomblob(8))),$p,$w,$l,$d,'RECEIVE','V7_CONSIGN_RETURN',$o,$note,$u)",
                            ("$p", prodId), ("$w", effWh), ("$l", locId), ("$d", retQty), ("$o", consignmentOrderId),
                            ("$note", $"Thu hồi hàng ký gửi từ đơn {kgCode}"), ("$u", actor));

                        if (retQty < heldQty)
                        {
                            var remQty = heldQty - retQty;
                            var origPrice = Scalar(c, "SELECT COALESCE(unit_price_vnd,0) FROM v7_order_lines WHERE id=$lid", ("$lid", lineId));
                            Run(c, "UPDATE v7_order_lines SET quantity=$rq, consignment_line_status='RETURNED', returned_at=$at, returned_warehouse_id=$w WHERE id=$lid",
                                ("$rq", retQty), ("$at", nowDisp), ("$w", effWh), ("$lid", lineId));
                            Run(c, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,consignment_line_status)
                                VALUES($o,$p,$rem,$price,$cost,'HELD')",
                                ("$o", consignmentOrderId), ("$p", prodId), ("$rem", remQty), ("$price", origPrice), ("$cost", unitCost));
                        }
                        else
                        {
                            Run(c, "UPDATE v7_order_lines SET consignment_line_status='RETURNED', returned_at=$at, returned_warehouse_id=$w WHERE id=$lid",
                                ("$at", nowDisp), ("$w", effWh), ("$lid", lineId));
                        }
                        totalReturned += (int)retQty;
                    }
                }

                RefreshConsignmentOrderStatus(c, consignmentOrderId);
            }

            var remHeld = Scalar(c, "SELECT COALESCE(SUM(quantity),0) FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL AND COALESCE(consignment_line_status,'HELD') IN ('','HELD')", ("$o", consignmentOrderId));
            Event(c, consignmentOrderId, actor, $"CONSIGNMENT_RETURNED:{totalReturned}");
            return (totalReturned, remHeld);
        });

        DemoDb.NotifyDevicesChanged();
        return res;
    }

    /// <summary>
    /// 3/ Đơn gia hạn: Cho phép chọn 1 hoặc nhiều thiết bị đang hoạt động, gói 1 tháng / 3 tháng / 12 tháng hoặc đánh mốc thời gian cụ thể,
    /// mở linh hoạt đơn giá thực thu trên từng xe, cập nhật mốc gia hạn sang bảng Thiết bị và sinh Hóa đơn công nợ RENEWAL gộp gọn bên Kế toán.
    /// </summary>
    public (long OrderId, string OrderCode, int RenewedCount, long TotalAmountVnd) CreateRenewalOrder(
        long actor,
        long? targetCustomerId,
        IReadOnlyList<V7RenewalLineDraft> lines,
        int durationMonths = 12,
        string? milestoneExpiryDate = null,
        string sourceType = "TNM",
        string paymentMethod = "DEBT",
        long? sellerRecordId = null,
        string? saleSource = null,
        string? renewedDate = null,
        string? notes = null,
        long? supplierIdOverride = null,
        bool recordSupplierDebt = true)
    {
        if (lines is null || lines.Count == 0)
            throw new InvalidOperationException("Vui lòng chọn ít nhất 1 thiết bị / xe cần gia hạn.");
        if (sourceType is not ("TNM" or "NCC" or "HTX" or "B2C"))
            sourceType = "TNM";
        if (paymentMethod is not ("DEBT" or "CASH"))
            paymentMethod = "DEBT";

        string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"];
        var renDate = VnDateTimeHelper.TodayVn;
        if (!string.IsNullOrWhiteSpace(renewedDate) && DateTime.TryParseExact(renewedDate.Trim(), formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedRen))
            renDate = parsedRen.Date;

        DateTime? milestoneDt = null;
        if (!string.IsNullOrWhiteSpace(milestoneExpiryDate))
        {
            if (!DateTime.TryParseExact(milestoneExpiryDate.Trim(), formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var pm))
                throw new InvalidOperationException("Mốc thời gian gia hạn không hợp lệ.");
            milestoneDt = pm.Date;
        }

        var effDur = durationMonths > 0 ? durationMonths : 12;

        var res = Tx(actor, c =>
        {
            Role(c, actor, "SELLER", "CSKH", "MANAGER", "ADMIN", "ACCOUNTANT", "WAREHOUSE");

            bool canTransferOnRenew = Scalar(c, @"SELECT COUNT(*) FROM app_users u
                WHERE u.id=$u AND u.is_active=1 AND (
                    u.is_owner=1
                    OR LOWER(u.username)='vanlt_it'
                    OR EXISTS (
                        SELECT 1 FROM user_roles ur JOIN roles r ON r.id=ur.role_id
                        WHERE ur.user_id=u.id AND ur.deleted_at IS NULL
                          AND UPPER(r.code) IN ('OWNER','ADMIN','MANAGER','ACCOUNTANT','CSKH','SELLER')
                    )
                )", ("$u", actor)) > 0;

            var distinctLines = lines.GroupBy(x => x.ActivationId).Select(g => g.First()).ToList();
            var resolvedRows = new List<(
                long ActId,
                long StockUnitId,
                long OldCustId,
                string OldCustName,
                long EffCustId,
                string EffCustName,
                long ProdId,
                string DevLabel,
                string Imei,
                string OldPlate,
                string EffPlate,
                string Vin,
                string EffOwnerName,
                string EffOwnerPhone,
                string PrevExpStr,
                string NextExpStr,
                long UnitPrice,
                long UnitCost,
                long? SupplierId,
                int LineDurMonths,
                bool IsCustomCost)>();

            long headerCustomerId = targetCustomerId is > 0 ? targetCustomerId.Value : 0;
            GroupPriceResolver.EnsureRenewalSupplierSchema(c, null);

            foreach (var draft in distinctLines)
            {
                using var dq = Cmd(c, @"SELECT a.id, a.stock_unit_id, a.customer_id, cu.name, a.product_id,
                        COALESCE(a.expires_at,''), COALESCE(a.is_pre_declared,0), u.imei, COALESCE(a.plate_no,''), COALESCE(a.vin_no,''),
                        COALESCE(a.owner_name,''), COALESCE(a.owner_phone,''),
                        COALESCE(NULLIF(a.device_type_label,''),
                            CASE WHEN p.sku='SP000001' THEN 'XANHGPS'
                                 WHEN p.sku IN ('DX00002','SP000019') THEN 'NASAGPS'
                                 WHEN p.sku='SP000005' THEN 'TDCGPS'
                                 WHEN p.sku='SP000012' THEN 'AICAM'
                                 WHEN p.sku='SP000006' THEN 'mGPS'
                                 ELSE p.sku END)
                    FROM activations a
                    JOIN stock_units u ON u.id=a.stock_unit_id
                    JOIN products p ON p.id=a.product_id
                    JOIN customers cu ON cu.id=a.customer_id
                    WHERE a.id=$id AND a.deleted_at IS NULL", ("$id", draft.ActivationId));
                using var dr = dq.ExecuteReader();
                if (!dr.Read())
                    throw new InvalidOperationException($"Không tìm thấy thiết bị #{draft.ActivationId} để gia hạn.");

                var actId = dr.GetInt64(0);
                var stockUnitId = dr.GetInt64(1);
                var oldCustId = dr.GetInt64(2);
                var oldCustName = dr.GetString(3);
                var prodId = dr.GetInt64(4);
                var curExpRaw = dr.GetString(5);
                var isPreDec = dr.GetInt64(6) == 1;
                var imei = dr.GetString(7);
                var oldPlate = dr.GetString(8);
                var vin = dr.GetString(9);
                var curOwner = dr.GetString(10);
                var curPhone = dr.GetString(11);
                var devLabel = dr.GetString(12);
                dr.Close();

                if (isPreDec)
                    throw new InvalidOperationException($"Xe '{(string.IsNullOrWhiteSpace(oldPlate) ? imei : oldPlate)}' mới khai báo hồ sơ chưa lắp đặt thiết bị, vui lòng tạo Đơn lắp đặt trước khi gia hạn.");

                long effCustId;
                if (targetCustomerId is > 0)
                {
                    effCustId = targetCustomerId.Value;
                    headerCustomerId = effCustId;
                }
                else
                {
                    effCustId = oldCustId;
                    if (headerCustomerId == 0)
                        headerCustomerId = oldCustId;
                    else if (headerCustomerId != oldCustId)
                        throw new InvalidOperationException("Các xe gộp chung trong 1 Đơn gia hạn phải thuộc cùng một HTX / Khách hàng (hoặc chọn Đơn vị / HTX nhận hóa đơn gia hạn để chuyển về chung 1 đơn vị).");
                }

                var effCustName = oldCustName;
                if (effCustId != oldCustId)
                {
                    if (!canTransferOnRenew)
                        throw new InvalidOperationException("Chỉ tài khoản Kế toán, Quản trị (Admin) hoặc Chủ sở hữu (Owner) mới được phép chuyển đổi HTX / Khách hàng khi lập Đơn gia hạn.");
                    effCustName = Str(c, "SELECT COALESCE(name,'') FROM customers WHERE id=$id AND deleted_at IS NULL", ("$id", effCustId));
                    if (string.IsNullOrWhiteSpace(effCustName))
                        throw new InvalidOperationException("Không tìm thấy Đơn vị / HTX / Khách hàng mới đã chọn.");
                }

                var prevDt = DateTime.TryParseExact(curExpRaw, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var pExp)
                    ? pExp.Date
                    : renDate;
                var prevStr = prevDt.ToString("yyyy-MM-dd");
                var baseStart = prevDt > renDate ? prevDt : renDate;

                DateTime? lineCustomTarget = milestoneDt;
                if (!string.IsNullOrWhiteSpace(draft.CustomNewExpiry) && DateTime.TryParseExact(draft.CustomNewExpiry.Trim(), formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var lineTarget))
                    lineCustomTarget = lineTarget.Date;

                var nextDt = lineCustomTarget ?? baseStart.AddMonths(effDur);
                if (nextDt <= prevDt && nextDt <= renDate)
                    throw new InvalidOperationException($"Mốc thời gian gia hạn mới ({nextDt:dd/MM/yyyy}) của xe {(string.IsNullOrWhiteSpace(oldPlate) ? imei : oldPlate)} phải lớn hơn ngày hiện tại / hạn cũ ({prevDt:dd/MM/yyyy}).");

                var calcMonths = (int)Math.Max(1, Math.Round(GroupPriceResolver.ComputeEffectiveRenewalMonths(effDur, baseStart, lineCustomTarget)));
                var autoPrice = GroupPriceResolver.ResolveRenewalPriceForDuration(c, null, effCustId, prodId, effDur, baseStart, lineCustomTarget, renDate);
                var unitPrice = draft.CustomPriceVnd is >= 0 ? draft.CustomPriceVnd.Value : autoPrice;
                var explicitSup = draft.SupplierId is > 0 ? draft.SupplierId : (supplierIdOverride is > 0 ? supplierIdOverride : null);
                var supQuote = GroupPriceResolver.ResolveRenewalSupplierAndCost(c, null, effCustId, prodId, effDur, baseStart, lineCustomTarget, renDate, stockUnitId, explicitSup);
                var unitCost = draft.CustomCostVnd is >= 0 ? draft.CustomCostVnd.Value : supQuote.TotalCostVnd;
                var isCustomCost = draft.IsCustomCost || (draft.CustomCostVnd is >= 0 && draft.CustomCostVnd.Value != supQuote.TotalCostVnd);

                var effPlate = !string.IsNullOrWhiteSpace(draft.NewPlateNo) ? draft.NewPlateNo.Trim() : oldPlate;
                var effOwner = draft.NewOwnerName is not null ? draft.NewOwnerName.Trim() : curOwner;
                var effPhone = draft.NewOwnerPhone is not null ? draft.NewOwnerPhone.Trim() : curPhone;

                resolvedRows.Add((actId, stockUnitId, oldCustId, oldCustName, effCustId, effCustName, prodId, devLabel, imei, oldPlate, effPlate, vin, effOwner, effPhone, prevStr, nextDt.ToString("yyyy-MM-dd"), unitPrice, unitCost, supQuote.SupplierId, calcMonths, isCustomCost));
            }

            var (resolvedSellerId, resolvedSellerLabel) = ResolveOrderSeller(c, headerCustomerId, actor, sellerRecordId, saleSource);
            var totalPrice = resolvedRows.Sum(x => x.UnitPrice);
            var totalCost = resolvedRows.Sum(x => x.UnitCost);
            var totalQty = resolvedRows.Count;
            var primaryProdId = resolvedRows[0].ProdId;
            var firstOwner = resolvedRows.Select(x => x.EffOwnerName).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "";
            var firstPhone = resolvedRows.Select(x => x.EffOwnerPhone).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? Str(c, "SELECT COALESCE(phone,'') FROM customers WHERE id=$id", ("$id", headerCustomerId));
            var allImeis = string.Join(", ", resolvedRows.Select(x => x.Imei));
            var allPlates = string.Join(", ", resolvedRows.Select(x => x.EffPlate).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
            var renStr = renDate.ToString("yyyy-MM-dd");
            var renIssuedStr = $"{renStr} {VnDateTimeHelper.NowVn:HH:mm:ss}";
            var headerDur = resolvedRows[0].LineDurMonths;
            var cleanNote = (notes ?? "").Trim();

            // 1. Tạo bản ghi Đơn gia hạn (PENDING trước khi thêm dòng để đi qua trigger khóa đơn COMPLETED)
            Run(c, @"INSERT INTO v7_orders(code,order_kind,customer_id,seller_id,seller_record_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,source,status,installer,installer_fee_vnd,no_install_fee,contact_name,customer_phone,sale_source,duration_months,deduct_stock,collect_on_delivery,plate_no,imei,notes,activated_at,record_supplier_debt)
                VALUES(lower(hex(randomblob(16))),'RENEWAL',$c,$actor,$sellerRec,$p,$qty,$price,$cost,'INTERNAL','PENDING','Gia hạn dịch vụ',0,1,$contact,$phone,$src,$dur,0,$cod,$plates,$imeis,$notes,$act,$recSup)",
                ("$c", headerCustomerId), ("$actor", actor), ("$sellerRec", resolvedSellerId), ("$p", primaryProdId),
                ("$qty", totalQty), ("$price", totalPrice), ("$cost", totalCost),
                ("$contact", firstOwner), ("$phone", firstPhone), ("$src", resolvedSellerLabel),
                ("$dur", headerDur), ("$cod", paymentMethod == "CASH" ? 1 : 0),
                ("$plates", allPlates), ("$imeis", allImeis), ("$notes", cleanNote), ("$act", renStr),
                ("$recSup", recordSupplierDebt ? 1 : 0));
            var ordId = Scalar(c, "SELECT last_insert_rowid()");
            var ordCode = $"GH7-{ordId:000000}";
            Run(c, "UPDATE v7_orders SET code=$code WHERE id=$id", ("$code", ordCode), ("$id", ordId));

            long firstRenewalId = 0;
            foreach (var row in resolvedRows)
            {
                Run(c, @"INSERT INTO renewals(activation_id,v7_order_id,customer_id,seller_id,seller_name,source_type,duration_months,renewed_at,previous_expiry,new_expiry,amount_vnd,payment_method,renewal_supplier_id,renewal_cost_vnd,record_supplier_debt,is_custom_cost)
                    VALUES($a,$o,$cust,$seller,$sellerName,$src,$dur,$renAt,$prev,$next,$amt,$pay,$supId,$renCost,$recSup,$isCustCost)",
                    ("$a", row.ActId), ("$o", ordId), ("$cust", row.EffCustId), ("$seller", resolvedSellerId),
                    ("$sellerName", resolvedSellerLabel), ("$src", sourceType), ("$dur", row.LineDurMonths),
                    ("$renAt", renStr), ("$prev", row.PrevExpStr), ("$next", row.NextExpStr), ("$amt", row.UnitPrice), ("$pay", paymentMethod),
                    ("$supId", row.SupplierId), ("$renCost", row.UnitCost), ("$recSup", recordSupplierDebt ? 1 : 0), ("$isCustCost", row.IsCustomCost ? 1 : 0));
                var renId = Scalar(c, "SELECT last_insert_rowid()");
                if (firstRenewalId == 0) firstRenewalId = renId;

                Run(c, @"INSERT INTO v7_order_lines(order_id,product_id,quantity,unit_price_vnd,unit_cost_snapshot_vnd,installer_fee_vnd,imei,plate_no,vin_no,stock_unit_id,activation_id,renewal_id,prev_expiry,new_expiry,supplier_id,is_custom_cost)
                    VALUES($o,$p,1,$price,$cost,0,$imei,$plate,$vin,$sid,$aid,$rid,$prev,$next,$supId,$isCustCost)",
                    ("$o", row.ActId > 0 ? ordId : ordId), ("$p", row.ProdId), ("$price", row.UnitPrice), ("$cost", row.UnitCost),
                    ("$imei", row.Imei), ("$plate", row.EffPlate), ("$vin", row.Vin),
                    ("$sid", row.StockUnitId), ("$aid", row.ActId), ("$rid", renId),
                    ("$prev", row.PrevExpStr), ("$next", row.NextExpStr), ("$supId", row.SupplierId), ("$isCustCost", row.IsCustomCost ? 1 : 0));

                var hasRenCancelCols = HasCol(c, "activations", "is_renewal_cancelled");
                var clearCancelSql = hasRenCancelCols
                    ? ", is_renewal_cancelled=0, cancel_reason_id=NULL, cancel_reason='', cancelled_renewal_at='', cancelled_renewal_by=NULL"
                    : "";
                var isTr = row.EffCustId != row.OldCustId;
                Run(c, $@"UPDATE activations
                    SET customer_id=$cust,
                        agency_name=CASE WHEN $tr=1 THEN $agency ELSE agency_name END,
                        seller_id=COALESCE($seller, seller_id),
                        plate_no=$plate,
                        owner_name=$owner,
                        owner_phone=$phone,
                        expires_at=$next,
                        status='ACTIVE',
                        last_renewed_at=$renAt,
                        renewal_count=COALESCE(renewal_count,0)+1{clearCancelSql},
                        updated_at=datetime('now')
                    WHERE id=$aid",
                    ("$cust", row.EffCustId), ("$tr", isTr ? 1 : 0), ("$agency", row.EffCustName),
                    ("$seller", resolvedSellerId), ("$plate", row.EffPlate), ("$owner", row.EffOwnerName),
                    ("$phone", row.EffOwnerPhone), ("$next", row.NextExpStr), ("$renAt", renStr), ("$aid", row.ActId));

                if (isTr)
                {
                    Run(c, "UPDATE stock_units SET customer_id=$cust WHERE id=$sid", ("$cust", row.EffCustId), ("$sid", row.StockUnitId));
                }
            }

            // 2. Chuyển trạng thái Đơn gia hạn sang COMPLETED
            Run(c, "UPDATE v7_orders SET status='COMPLETED', completed_at=CURRENT_TIMESTAMP WHERE id=$id", ("$id", ordId));
            Event(c, ordId, actor, "CREATED");
            Event(c, ordId, actor, "COMPLETED");

            // 3. Tạo Hóa đơn công nợ RENEWAL gộp gọn cho Đơn gia hạn bên Kế toán (/finance)
            var invNo = "GH-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
            var sellerSeg = !string.IsNullOrWhiteSpace(resolvedSellerLabel) ? $" · NV bán hàng: {resolvedSellerLabel}" : "";
            var summaryNote = resolvedRows.Count == 1
                ? $"Đơn gia hạn {ordCode} ({resolvedRows[0].LineDurMonths} tháng) · Thiết bị: {resolvedRows[0].DevLabel} (IMEI: {resolvedRows[0].Imei}{(string.IsNullOrWhiteSpace(resolvedRows[0].EffPlate) ? "" : $" · Biển số: {resolvedRows[0].EffPlate}")} · Hạn: {resolvedRows[0].PrevExpStr} → {resolvedRows[0].NextExpStr}){sellerSeg}"
                : $"Đơn gia hạn {ordCode} ({resolvedRows.Count} thiết bị){sellerSeg}{(string.IsNullOrWhiteSpace(cleanNote) ? "" : $" · {cleanNote}")}";

            Run(c, @"INSERT INTO invoices(invoice_no,invoice_type,customer_id,v7_order_id,renewal_id,issued_at,due_at,amount_vnd,status,notes)
                VALUES($no,'RENEWAL',$c,$o,$r,$issued,date($renAt,'+30 days'),$amt,$st,$notes)",
                ("$no", invNo), ("$c", headerCustomerId), ("$o", ordId),
                ("$r", resolvedRows.Count == 1 ? firstRenewalId : (long?)null),
                ("$issued", renIssuedStr), ("$renAt", renStr), ("$amt", totalPrice),
                ("$st", totalPrice <= 0 ? "PAID" : "OPEN"), ("$notes", summaryNote));
            var invId = Scalar(c, "SELECT last_insert_rowid()");

            foreach (var row in resolvedRows)
            {
                var lineDesc = $"Gia hạn ({row.LineDurMonths}T: {row.PrevExpStr} → {row.NextExpStr}) · {row.DevLabel} · IMEI: {row.Imei}{(string.IsNullOrWhiteSpace(row.EffPlate) ? "" : $" · BS: {row.EffPlate}")}";
                Run(c, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,1,$u)",
                    ("$i", invId), ("$d", lineDesc), ("$p", row.ProdId), ("$u", row.UnitPrice));
            }

            if (paymentMethod == "CASH" && totalPrice > 0)
            {
                var ptNo = "PT-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                var catId = Scalar(c, "SELECT COALESCE((SELECT id FROM expense_categories WHERE code='THU_GIA_HAN' LIMIT 1), 0)");
                var custName = resolvedRows[0].EffCustName;
                Run(c, @"INSERT INTO payments(payment_no,direction,paid_at,method,amount_vnd,notes,expense_category_id,customer_id,v7_order_id,payee_name,reference_doc)
                    VALUES($no,'IN',datetime('now','+7 hours'),'CASH',$amt,$note,$cat,$cust,$ord,$payee,$ref)",
                    ("$no", ptNo), ("$amt", totalPrice), ("$note", $"Thu thanh toán Đơn gia hạn {ordCode} ({invNo})"),
                    ("$cat", catId > 0 ? catId : null), ("$cust", headerCustomerId), ("$ord", ordId), ("$payee", custName), ("$ref", invNo));
                var payId = Scalar(c, "SELECT last_insert_rowid()");
                Run(c, "INSERT INTO payment_allocations(payment_id,invoice_id,allocated_vnd) VALUES($p,$i,$amt)",
                    ("$p", payId), ("$i", invId), ("$amt", totalPrice));
                Run(c, "UPDATE invoices SET status='PAID' WHERE id=$i", ("$i", invId));
            }

            // 4. Tự động treo Chứng từ Công nợ Phải trả NCC (GNCC-... · PURCHASE) bên Kế toán (/finance) theo Giá gia hạn NCC
            GroupPriceResolver.SyncRenewalOrderSupplierInvoices(c, null, ordId, actor, IsMainDeveloper(c, actor));

            if (!IsMainDeveloper(c, actor))
            {
                Run(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,'RENEWAL_ORDER','V7_ORDER',$id,$d)",
                    ("$actor", actor > 0 ? actor : null), ("$id", ordId),
                    ("$d", $"Tạo & hoàn thành Đơn gia hạn {ordCode} ({resolvedRows.Count} thiết bị · Tổng {totalPrice:N0} ₫ · {paymentMethod} · NV: {resolvedSellerLabel})"));
            }

            return (ordId, ordCode, resolvedRows.Count, totalPrice);
        });

        DemoDb.NotifyDevicesChanged();
        return res;
    }

    /// <summary>
    /// Cho phép nhân viên (CSKH, Kế toán, Quản lý, Sale, Kho, Kỹ thuật, Admin, Owner) cập nhật lại Thời gian gia hạn (Mốc hạn mới / Ngày hết hạn),
    /// Ngày gia hạn, Đơn giá gia hạn, Biển số, Chủ xe / Số khung, NV bán hàng và Ghi chú trên Đơn gia hạn (GH7-...) chưa chốt sổ Kế toán.
    /// Đồng bộ tự động sang renewals, activations (expires_at) & chứng từ RENEWAL bên Kế toán, kèm ghi Log chi tiết Trước -> Sau.
    /// </summary>
    public string UpdateRenewalOrder(
        long actor,
        long id,
        string? renewedDate,
        long? sellerRecordId,
        string? saleSource,
        string? notes,
        IReadOnlyList<V7RenewalOrderLineUpdate> lineUpdates,
        long? targetCustomerId = null,
        bool? recordSupplierDebt = null)
    {
        if (lineUpdates is null || lineUpdates.Count == 0)
            throw new InvalidOperationException("Không có dòng thiết bị nào để cập nhật trên Đơn gia hạn.");

        string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"];

        using var syncScope = AuditRuntime.AllowCompletedOrderSync();
        var summaryMsg = Tx(actor, c =>
        {
            if (!CanAdjustCompletedOrder(c, actor))
                throw new UnauthorizedAccessException("Tài khoản không có quyền điều chỉnh đơn hàng đã hoàn thành (chỉ Kế toán, Chủ sở hữu hoặc Vai trò được chỉ định).");
            var isMain = IsMainDeveloper(c, actor);
            GroupPriceResolver.EnsureRenewalSupplierSchema(c, null);

            using var oq = Cmd(c, @"SELECT o.code, COALESCE(o.order_kind,'INSTALL'), o.status, o.customer_id,
                    COALESCE(o.activated_at,''), COALESCE(o.sale_source,''), COALESCE(o.notes,''), COALESCE(o.unit_price_vnd,0),
                    COALESCE(cu.name,''), COALESCE(o.record_supplier_debt, 1), COALESCE(o.unit_cost_snapshot_vnd, 0)
                FROM v7_orders o
                LEFT JOIN customers cu ON cu.id=o.customer_id
                WHERE o.id=$id AND o.deleted_at IS NULL", ("$id", id));
            using var or = oq.ExecuteReader();
            if (!or.Read())
                throw new InvalidOperationException("Không tìm thấy Đơn gia hạn hoặc đơn đã bị xóa.");
            var ordCode = or.GetString(0);
            var ordKind = or.GetString(1);
            var ordStatus = or.GetString(2);
            var oldCustId = or.GetInt64(3);
            var oldRenAt = or.GetString(4);
            var oldSaleSource = or.GetString(5);
            var oldNotes = or.GetString(6);
            var oldTotalPrice = or.GetInt64(7);
            var oldCustName = or.GetString(8);
            var oldRecSupDebt = or.GetInt64(9) == 1;
            var oldTotalCost = or.GetInt64(10);
            or.Close();
            var effRecSupDebt = recordSupplierDebt ?? oldRecSupDebt;

            if (!string.Equals(ordKind, "RENEWAL", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Thao tác này chỉ áp dụng cho Đơn gia hạn (GH7-...).");
            if (ordStatus == "CANCELLED")
                throw new InvalidOperationException("Đơn gia hạn đã hủy, không thể cập nhật.");

            var lockedCount = Scalar(c, @"SELECT
                (SELECT COUNT(*) FROM invoices WHERE v7_order_id=$o AND deleted_at IS NULL AND COALESCE(is_locked,0)=1)
              + (SELECT COUNT(*) FROM renewals WHERE v7_order_id=$o AND deleted_at IS NULL AND COALESCE(is_locked,0)=1)",
                ("$o", id));
            if (!isMain && lockedCount > 0)
                throw new InvalidOperationException($"Đơn gia hạn {ordCode} đã được Kế toán chốt số / khóa sổ, không thể chỉnh sửa.");

            var effCustId = targetCustomerId is > 0 ? targetCustomerId.Value : oldCustId;
            var isChangingCust = effCustId != oldCustId;
            var effCustName = oldCustName;
            if (isChangingCust)
            {
                bool canTransfer = Scalar(c, @"SELECT COUNT(*) FROM app_users u
                    WHERE u.id=$u AND u.is_active=1 AND (
                        u.is_owner=1
                        OR LOWER(u.username)='vanlt_it'
                        OR EXISTS (
                            SELECT 1 FROM user_roles ur JOIN roles r ON r.id=ur.role_id
                            WHERE ur.user_id=u.id AND ur.deleted_at IS NULL
                              AND UPPER(r.code) IN ('OWNER','ADMIN','MANAGER','ACCOUNTANT','CSKH','SELLER')
                        )
                    )", ("$u", actor)) > 0;
                if (!canTransfer)
                    throw new UnauthorizedAccessException("Tài khoản không có quyền chuyển đổi Đại lý / HTX / Khách lẻ trên Đơn gia hạn.");

                effCustName = Str(c, "SELECT COALESCE(name,'') FROM customers WHERE id=$id AND deleted_at IS NULL", ("$id", effCustId));
                if (string.IsNullOrWhiteSpace(effCustName))
                    throw new InvalidOperationException("Không tìm thấy Đại lý / HTX / Khách lẻ mới đã chọn.");
            }

            var renDt = VnDateTimeHelper.TodayVn;
            var rawRen = !string.IsNullOrWhiteSpace(renewedDate) ? renewedDate.Trim() : oldRenAt.Trim();
            if (!string.IsNullOrWhiteSpace(rawRen) && DateTime.TryParseExact(rawRen, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var pRen))
                renDt = pRen.Date;
            var renStr = renDt.ToString("yyyy-MM-dd");

            var (resolvedSellerId, resolvedSellerLabel) = ResolveOrderSeller(c, effCustId, actor, sellerRecordId, isChangingCust && sellerRecordId is null or <= 0 ? null : saleSource);
            var cleanNotes = (notes ?? "").Trim();
            var updateMap = lineUpdates.GroupBy(x => x.LineId).ToDictionary(g => g.Key, g => g.Last());

            using var lq = Cmd(c, @"SELECT l.id, l.product_id, COALESCE(l.imei,''), COALESCE(l.plate_no,''), COALESCE(l.vin_no,''),
                    COALESCE(l.prev_expiry,''), COALESCE(l.new_expiry,''), l.unit_price_vnd,
                    COALESCE(l.activation_id,0), COALESCE(l.renewal_id,0),
                    COALESCE(NULLIF(a.device_type_label,''), p.name, p.sku),
                    COALESCE(l.unit_cost_snapshot_vnd, 0), COALESCE(l.supplier_id, 0), COALESCE(l.stock_unit_id, 0), COALESCE(l.is_custom_cost, 0)
                FROM v7_order_lines l
                JOIN products p ON p.id=l.product_id
                LEFT JOIN activations a ON a.id=l.activation_id
                WHERE l.order_id=$o AND l.deleted_at IS NULL
                ORDER BY l.id ASC", ("$o", id));
            var dbLines = new List<(long LineId, long ProdId, string Imei, string OldPlate, string OldVin, string OldPrevExp, string OldNewExp, long OldPrice, long ActId, long RenId, string DevLabel, long OldCost, long OldSupId, long StockUnitId, bool OldIsCustomCost)>();
            using (var lr = lq.ExecuteReader())
            {
                while (lr.Read())
                {
                    dbLines.Add((lr.GetInt64(0), lr.GetInt64(1), lr.GetString(2), lr.GetString(3), lr.GetString(4),
                                 lr.GetString(5), lr.GetString(6), lr.GetInt64(7), lr.GetInt64(8), lr.GetInt64(9), lr.GetString(10),
                                 lr.GetInt64(11), lr.GetInt64(12), lr.GetInt64(13), lr.GetInt64(14) == 1));
                }
            }

            var actorLabel = actor > 0
                ? Str(c, "SELECT CASE WHEN COALESCE(TRIM(display_name),'')<>'' THEN TRIM(display_name) || ' (' || username || ')' ELSE username END FROM app_users WHERE id=$u", ("$u", actor))
                : "Hệ thống";
            if (string.IsNullOrWhiteSpace(actorLabel)) actorLabel = $"User#{actor}";

            long newTotalPrice = 0;
            long newTotalCost = 0;
            var allPlates = new List<string>();
            var allVins = new List<string>();
            var lineDiffLogs = new List<string>();
            var updatedInvoiceRows = new List<(long ProdId, string DevLabel, string Imei, string Plate, string PrevExp, string NextExp, int Months, long UnitPrice, long RenId)>();
            int firstLineMonths = 12;

            for (int idx = 0; idx < dbLines.Count; idx++)
            {
                var ln = dbLines[idx];
                updateMap.TryGetValue(ln.LineId, out var upd);

                var prevExpRaw = !string.IsNullOrWhiteSpace(upd?.PrevExpiry) ? upd.PrevExpiry.Trim() : ln.OldPrevExp.Trim();
                var newExpRaw = !string.IsNullOrWhiteSpace(upd?.NewExpiry) ? upd.NewExpiry.Trim() : ln.OldNewExp.Trim();

                if (!DateTime.TryParseExact(prevExpRaw, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var prevDt))
                    prevDt = renDt;
                if (!DateTime.TryParseExact(newExpRaw, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var newDt))
                    throw new InvalidOperationException($"Mốc hạn mới (Ngày hết hạn) của xe {(string.IsNullOrWhiteSpace(ln.OldPlate) ? ln.Imei : ln.OldPlate)} không hợp lệ.");

                var prevStr = prevDt.ToString("yyyy-MM-dd");
                var newStr = newDt.ToString("yyyy-MM-dd");
                var unitPrice = upd is not null ? Math.Max(0, upd.UnitPriceVnd) : ln.OldPrice;
                var effPlate = upd?.PlateNo is not null ? upd.PlateNo.Trim() : ln.OldPlate;
                var effVin = upd?.VinNo is not null ? upd.VinNo.Trim() : ln.OldVin;
                var calcMonths = Math.Max(1, (int)Math.Round((newDt - prevDt).TotalDays / 30.4375));
                if (idx == 0) firstLineMonths = calcMonths;

                var explicitSupId = upd?.SupplierId is > 0 ? upd.SupplierId : (ln.OldSupId > 0 ? ln.OldSupId : (long?)null);
                var supQuote = GroupPriceResolver.ResolveRenewalSupplierAndCost(
                    c, null, effCustId, ln.ProdId, calcMonths, prevDt > renDt ? prevDt : renDt, newDt, renDt,
                    ln.StockUnitId > 0 ? ln.StockUnitId : null, explicitSupId);
                var resolvedSupId = supQuote.SupplierId;
                var datesOrCustChanged = isChangingCust || !string.Equals(ln.OldPrevExp, prevStr, StringComparison.OrdinalIgnoreCase) || !string.Equals(ln.OldNewExp, newStr, StringComparison.OrdinalIgnoreCase);
                var unitCost = upd?.CustomCostVnd is >= 0
                    ? upd.CustomCostVnd.Value
                    : (datesOrCustChanged || ln.OldCost <= 0 ? supQuote.TotalCostVnd : ln.OldCost);
                var nextIsCustomCost = upd?.IsCustomCost ?? (upd?.CustomCostVnd is >= 0
                    ? upd.CustomCostVnd.Value != supQuote.TotalCostVnd || (ln.OldIsCustomCost && upd.CustomCostVnd.Value == ln.OldCost)
                    : ln.OldIsCustomCost);

                Run(c, @"UPDATE v7_order_lines
                    SET prev_expiry=$prev, new_expiry=$next, unit_price_vnd=$price, unit_cost_snapshot_vnd=$cost, supplier_id=$sup, is_custom_cost=$isCustCost, plate_no=$plate, vin_no=$vin
                    WHERE id=$lid",
                    ("$prev", prevStr), ("$next", newStr), ("$price", unitPrice), ("$cost", unitCost), ("$sup", resolvedSupId), ("$isCustCost", nextIsCustomCost ? 1 : 0), ("$plate", effPlate), ("$vin", effVin), ("$lid", ln.LineId));

                long resolvedRenId = ln.RenId;
                if (resolvedRenId <= 0 && ln.ActId > 0)
                {
                    resolvedRenId = Scalar(c, "SELECT COALESCE((SELECT id FROM renewals WHERE v7_order_id=$o AND activation_id=$a AND deleted_at IS NULL ORDER BY id DESC LIMIT 1), 0)",
                        ("$o", id), ("$a", ln.ActId));
                }

                if (resolvedRenId > 0)
                {
                    Run(c, @"UPDATE renewals
                        SET customer_id=$cust, renewed_at=$renAt, previous_expiry=$prev, new_expiry=$next, duration_months=$dur,
                            amount_vnd=$amt, renewal_supplier_id=$sup, renewal_cost_vnd=$cost, record_supplier_debt=$recSup, is_custom_cost=$isCustCost,
                            seller_id=COALESCE($seller, seller_id),
                            seller_name=CASE WHEN $sellerName<>'' THEN $sellerName ELSE seller_name END
                        WHERE id=$rid AND deleted_at IS NULL",
                        ("$cust", effCustId), ("$renAt", renStr), ("$prev", prevStr), ("$next", newStr), ("$dur", calcMonths),
                        ("$amt", unitPrice), ("$sup", resolvedSupId), ("$cost", unitCost), ("$recSup", effRecSupDebt ? 1 : 0), ("$isCustCost", nextIsCustomCost ? 1 : 0),
                        ("$seller", resolvedSellerId), ("$sellerName", resolvedSellerLabel), ("$rid", resolvedRenId));
                }

                if (ln.ActId > 0)
                {
                    var latestExp = Str(c, @"SELECT COALESCE((SELECT new_expiry FROM renewals
                        WHERE activation_id=$a AND deleted_at IS NULL
                        ORDER BY renewed_at DESC, id DESC LIMIT 1), '')", ("$a", ln.ActId));
                    var latestRenAt = Str(c, @"SELECT COALESCE((SELECT MAX(renewed_at) FROM renewals
                        WHERE activation_id=$a AND deleted_at IS NULL), '')", ("$a", ln.ActId));
                    var targetActExp = !string.IsNullOrWhiteSpace(latestExp) ? latestExp : newStr;
                    var targetActRenAt = !string.IsNullOrWhiteSpace(latestRenAt) ? latestRenAt : renStr;

                    Run(c, @"UPDATE activations
                        SET customer_id=CASE WHEN $chg=1 THEN $cust ELSE customer_id END,
                            agency_name=CASE WHEN $chg=1 THEN $agency ELSE agency_name END,
                            expires_at=$exp,
                            last_renewed_at=$lat,
                            plate_no=$plate,
                            vin_no=CASE WHEN $vin<>'' THEN $vin ELSE vin_no END,
                            seller_id=CASE WHEN $chg=1 THEN $seller ELSE COALESCE($seller, seller_id) END,
                            updated_at=datetime('now'),
                            updated_by=$actor
                        WHERE id=$aid AND deleted_at IS NULL",
                        ("$chg", isChangingCust ? 1 : 0), ("$cust", effCustId), ("$agency", effCustName),
                        ("$exp", targetActExp), ("$lat", targetActRenAt), ("$plate", effPlate), ("$vin", effVin),
                        ("$seller", resolvedSellerId), ("$actor", actor > 0 ? actor : null), ("$aid", ln.ActId));

                    if (isChangingCust)
                    {
                        Run(c, "UPDATE stock_units SET customer_id=$cust, updated_at=CURRENT_TIMESTAMP WHERE id=(SELECT stock_unit_id FROM activations WHERE id=$aid)",
                            ("$cust", effCustId), ("$aid", ln.ActId));
                    }
                }

                var itemDiffs = new List<string>();
                if (isChangingCust)
                    itemDiffs.Add($"ĐV/KH: [{oldCustName}] → [{effCustName}]");
                if (!string.Equals(ln.OldNewExp, newStr, StringComparison.OrdinalIgnoreCase))
                    itemDiffs.Add($"Ngày hết hạn: {ln.OldNewExp} → {newStr}");
                if (!string.Equals(ln.OldPrevExp, prevStr, StringComparison.OrdinalIgnoreCase))
                    itemDiffs.Add($"Hạn cũ: {ln.OldPrevExp} → {prevStr}");
                if (ln.OldPrice != unitPrice)
                    itemDiffs.Add($"Giá GH: {ln.OldPrice:N0} ₫ → {unitPrice:N0} ₫");
                if (ln.OldCost != unitCost)
                    itemDiffs.Add($"Giá GH NCC: {ln.OldCost:N0} ₫ → {unitCost:N0} ₫");
                if (!string.Equals(ln.OldPlate, effPlate, StringComparison.Ordinal))
                    itemDiffs.Add($"Biển số: {(string.IsNullOrWhiteSpace(ln.OldPlate) ? "—" : ln.OldPlate)} → {(string.IsNullOrWhiteSpace(effPlate) ? "—" : effPlate)}");
                if (!string.Equals(ln.OldVin, effVin, StringComparison.Ordinal))
                    itemDiffs.Add($"Chủ xe/SK: {(string.IsNullOrWhiteSpace(ln.OldVin) ? "—" : ln.OldVin)} → {(string.IsNullOrWhiteSpace(effVin) ? "—" : effVin)}");

                if (itemDiffs.Count > 0)
                {
                    var vehTag = $"{ln.Imei}{(string.IsNullOrWhiteSpace(effPlate) ? "" : $" ({effPlate})")}";
                    var perVehLog = $"[{vehTag}: {string.Join(", ", itemDiffs)}]";
                    lineDiffLogs.Add(perVehLog);

                    if (!isMain && ln.ActId > 0)
                    {
                        Run(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,'UPDATE_RENEWAL_ORDER','ACTIVATION',$aid,$d)",
                            ("$actor", actor > 0 ? actor : null), ("$aid", ln.ActId),
                            ("$d", $"[{actorLabel}] Cập nhật từ Đơn gia hạn {ordCode} · IMEI {vehTag}: {string.Join(" · ", itemDiffs)}"));
                    }
                }

                newTotalPrice += unitPrice;
                newTotalCost += unitCost;
                if (!string.IsNullOrWhiteSpace(effPlate)) allPlates.Add(effPlate);
                if (!string.IsNullOrWhiteSpace(effVin)) allVins.Add(effVin);
                updatedInvoiceRows.Add((ln.ProdId, ln.DevLabel, ln.Imei, effPlate, prevStr, newStr, calcMonths, unitPrice, resolvedRenId));
            }

            Run(c, @"UPDATE v7_orders
                SET customer_id=$cust,
                    unit_price_vnd=$tot,
                    unit_cost_snapshot_vnd=$cost,
                    record_supplier_debt=$recSup,
                    duration_months=$dur,
                    activated_at=$renAt,
                    seller_record_id=CASE WHEN $chg=1 THEN $seller ELSE COALESCE($seller, seller_record_id) END,
                    sale_source=CASE WHEN $src<>'' THEN $src ELSE sale_source END,
                    plate_no=$plates,
                    vin_no=$vins,
                    notes=$notes
                WHERE id=$id",
                ("$cust", effCustId),
                ("$chg", isChangingCust ? 1 : 0),
                ("$tot", newTotalPrice),
                ("$cost", newTotalCost),
                ("$recSup", effRecSupDebt ? 1 : 0),
                ("$dur", firstLineMonths),
                ("$renAt", renStr),
                ("$seller", resolvedSellerId),
                ("$src", resolvedSellerLabel),
                ("$plates", string.Join(", ", allPlates.Distinct())),
                ("$vins", string.Join(", ", allVins.Distinct())),
                ("$notes", cleanNotes),
                ("$id", id));

            // Đồng bộ Hóa đơn công nợ RENEWAL chưa chốt số bên Kế toán (/finance)
            var renInvId = Scalar(c, "SELECT COALESCE((SELECT id FROM invoices WHERE v7_order_id=$o AND invoice_type='RENEWAL' AND deleted_at IS NULL AND status<>'VOID' ORDER BY id DESC LIMIT 1), 0)", ("$o", id));
            if (renInvId > 0)
            {
                var sellerSeg = !string.IsNullOrWhiteSpace(resolvedSellerLabel) ? $" · NV bán hàng: {resolvedSellerLabel}" : "";
                var summaryNote = updatedInvoiceRows.Count == 1
                    ? $"Đơn gia hạn {ordCode} ({updatedInvoiceRows[0].Months} tháng) · Thiết bị: {updatedInvoiceRows[0].DevLabel} (IMEI: {updatedInvoiceRows[0].Imei}{(string.IsNullOrWhiteSpace(updatedInvoiceRows[0].Plate) ? "" : $" · Biển số: {updatedInvoiceRows[0].Plate}")} · Hạn: {updatedInvoiceRows[0].PrevExp} → {updatedInvoiceRows[0].NextExp}){sellerSeg}"
                    : $"Đơn gia hạn {ordCode} ({updatedInvoiceRows.Count} thiết bị){sellerSeg}{(string.IsNullOrWhiteSpace(cleanNotes) ? "" : $" · {cleanNotes}")}";

                var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
                Run(c, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                    ("$now", nowIso), ("$actor", isMain ? null : (actor > 0 ? actor : null)), ("$i", renInvId));
                foreach (var rRow in updatedInvoiceRows)
                {
                    var lineDesc = $"Gia hạn ({rRow.Months}T: {rRow.PrevExp} → {rRow.NextExp}) · {rRow.DevLabel} · IMEI: {rRow.Imei}{(string.IsNullOrWhiteSpace(rRow.Plate) ? "" : $" · BS: {rRow.Plate}")}";
                    Run(c, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,1,$u)",
                        ("$i", renInvId), ("$d", lineDesc), ("$p", rRow.ProdId), ("$u", rRow.UnitPrice));
                }

                // Nếu hóa đơn thu tiền mặt 1 lần lúc tạo đơn (1 phân bổ thanh toán duy nhất) thì cập nhật đồng bộ phiếu thu
                var allocCount = Scalar(c, "SELECT COUNT(*) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", renInvId));
                var isCodOrder = Scalar(c, "SELECT COALESCE(collect_on_delivery,0) FROM v7_orders WHERE id=$o", ("$o", id)) == 1;
                if (isChangingCust && allocCount > 0)
                {
                    Run(c, "UPDATE payments SET customer_id=$cust, payee_name=$payee WHERE id IN (SELECT payment_id FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL) AND deleted_at IS NULL",
                        ("$cust", effCustId), ("$payee", effCustName), ("$i", renInvId));
                }
                if (isCodOrder && allocCount == 1 && newTotalPrice > 0)
                {
                    var onlyPayId = Scalar(c, "SELECT payment_id FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL LIMIT 1", ("$i", renInvId));
                    Run(c, "UPDATE payment_allocations SET allocated_vnd=$amt WHERE invoice_id=$i AND deleted_at IS NULL", ("$amt", newTotalPrice), ("$i", renInvId));
                    if (onlyPayId > 0)
                        Run(c, "UPDATE payments SET amount_vnd=$amt WHERE id=$p AND deleted_at IS NULL", ("$amt", newTotalPrice), ("$p", onlyPayId));
                }

                var paid = Scalar(c, "SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", renInvId));
                var offset = Scalar(c, "SELECT COALESCE(offset_vnd,0) FROM invoices WHERE id=$i", ("$i", renInvId));
                var settled = paid + offset;
                if (!isMain && settled > 0 && newTotalPrice < settled)
                    throw new InvalidOperationException($"Hóa đơn gia hạn của đơn {ordCode} đã thu / đối trừ {settled:N0} ₫, không thể điều chỉnh giảm tổng thu khách hàng ({newTotalPrice:N0} ₫) xuống thấp hơn số đã thu.");
                var nextInvSt = newTotalPrice <= 0 ? "PAID" : (settled <= 0 ? "OPEN" : (settled >= newTotalPrice ? "PAID" : "PARTIAL"));
                Run(c, "UPDATE invoices SET customer_id=$cust, amount_vnd=$amt, status=$st, due_at=date($renAt,'+30 days'), notes=$notes WHERE id=$i",
                    ("$cust", effCustId), ("$amt", newTotalPrice), ("$st", nextInvSt), ("$renAt", renStr), ("$notes", summaryNote), ("$i", renInvId));
            }

            // Đồng bộ Chứng từ Công nợ Phải trả NCC (GNCC-... · PURCHASE) bên Kế toán (/finance)
            GroupPriceResolver.SyncRenewalOrderSupplierInvoices(c, null, id, actor, isMain);

            SyncOpenSellerCommissions(c);
            Event(c, id, actor, "UPDATED_RENEWAL_ORDER");

            var headerDiffs = new List<string>();
            if (isChangingCust)
                headerDiffs.Add($"ĐV/KH: [{oldCustName}] → [{effCustName}]");
            if (!string.Equals(oldRenAt, renStr, StringComparison.OrdinalIgnoreCase))
                headerDiffs.Add($"Ngày GH: {(string.IsNullOrWhiteSpace(oldRenAt) ? "—" : oldRenAt)} → {renStr}");
            if (oldTotalPrice != newTotalPrice)
                headerDiffs.Add($"Tổng tiền: {oldTotalPrice:N0} ₫ → {newTotalPrice:N0} ₫");
            if (oldTotalCost != newTotalCost || oldRecSupDebt != effRecSupDebt)
                headerDiffs.Add($"Công nợ NCC: {(oldRecSupDebt ? $"{oldTotalCost:N0} ₫" : "Tắt")} → {(effRecSupDebt ? $"{newTotalCost:N0} ₫" : "Tắt")}");
            if (!string.IsNullOrWhiteSpace(resolvedSellerLabel) && !string.Equals(oldSaleSource, resolvedSellerLabel, StringComparison.Ordinal))
                headerDiffs.Add($"NV bán hàng: {(string.IsNullOrWhiteSpace(oldSaleSource) ? "—" : oldSaleSource)} → {resolvedSellerLabel}");
            if (!string.Equals(oldNotes, cleanNotes, StringComparison.Ordinal))
                headerDiffs.Add($"Ghi chú: {(string.IsNullOrWhiteSpace(oldNotes) ? "—" : oldNotes)} → {(string.IsNullOrWhiteSpace(cleanNotes) ? "—" : cleanNotes)}");
            headerDiffs.AddRange(lineDiffLogs);

            var diffText = headerDiffs.Count > 0 ? string.Join(" · ", headerDiffs) : "Xác nhận lưu giữ nguyên thông tin Đơn gia hạn";
            if (!isMain)
            {
                Run(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,'UPDATE_RENEWAL_ORDER','V7_ORDER',$id,$d)",
                    ("$actor", actor > 0 ? actor : null), ("$id", id),
                    ("$d", $"[{actorLabel}] Cập nhật Đơn gia hạn {ordCode}: {diffText}"));
            }

            return $"Đã cập nhật Đơn gia hạn {ordCode} ({diffText}), đồng bộ Ngày hết hạn sang Thiết bị & Hóa đơn Kế toán và ghi Log hệ thống!";
        });

        DemoDb.NotifyDevicesChanged();
        return summaryMsg;
    }

    private static string Status(SqliteConnection c, long id)
    {
        using var q = Cmd(c, "SELECT status FROM v7_orders WHERE id=$id AND deleted_at IS NULL", ("$id", id));
        return q.ExecuteScalar()?.ToString() ?? throw new InvalidOperationException("Không thấy đơn.");
    }

    public void Approve(long actor, long id, long warehouse)
    {
        Tx(actor, c => {
            Role(c, actor, "ADMIN", "MANAGER", "WAREHOUSE", "ACCOUNTANT", "CSKH");
            var st = Status(c, id);
            if (st is "COMPLETED" or "CANCELLED") throw new InvalidOperationException("Đơn đã hoàn tất hoặc đã hủy.");
            if (Scalar(c, "SELECT COUNT(*) FROM warehouses WHERE id=$w AND deleted_at IS NULL", ("$w", warehouse)) == 0)
                throw new InvalidOperationException("Kho không tồn tại.");
            var nextSt = st == "PENDING" ? "APPROVED" : st;
            Run(c, "UPDATE v7_orders SET status=$st,warehouse_id=$w WHERE id=$id", ("$st", nextSt), ("$w", warehouse), ("$id", id));
            Event(c, id, actor, "APPROVED");
            return 0;
        });
    }

    private static void ApplyDispatchInternal(SqliteConnection c, long actor, long id, bool partner, string installer, long? installerEmployeeId, bool? deductStock, long? warehouseId)
    {
        var curSt = Status(c, id);
        if (curSt is "COMPLETED" or "CANCELLED") throw new InvalidOperationException("Đơn đã hoàn tất hoặc đã hủy.");

        bool effectiveDeduct = deductStock ?? (Scalar(c, "SELECT COALESCE(deduct_stock, 1) FROM v7_orders WHERE id=$id", ("$id", id)) == 1);

        if (warehouseId is > 0 && Scalar(c, "SELECT COUNT(*) FROM warehouses WHERE id=$w AND deleted_at IS NULL", ("$w", warehouseId.Value)) > 0)
        {
            Run(c, "UPDATE v7_orders SET warehouse_id=$w WHERE id=$id", ("$w", warehouseId.Value), ("$id", id));
        }

        long? empId = installerEmployeeId is > 0 ? installerEmployeeId : null;
        string installerName = (installer ?? "").Trim();
        long totalFee = 0;
        bool isNoInstallFee = Scalar(c, "SELECT COALESCE(no_install_fee, 0) FROM v7_orders WHERE id=$id", ("$id", id)) == 1;

        if (empId.HasValue)
        {
            var empName = Str(c, "SELECT full_name FROM employees WHERE id=$id AND deleted_at IS NULL", ("$id", empId.Value));
            if (string.IsNullOrWhiteSpace(empName)) throw new InvalidOperationException("Nhân sự lắp đặt không tồn tại.");
            if (string.IsNullOrWhiteSpace(installerName)) installerName = empName;

            using var lq = Cmd(c, "SELECT id,product_id,quantity FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL", ("$o", id));
            using var lr = lq.ExecuteReader();
            var orderLines = new List<(long LineId, long ProductId, long Qty)>();
            while (lr.Read()) orderLines.Add((lr.GetInt64(0), lr.GetInt64(1), lr.GetInt64(2)));
            lr.Close();

            foreach (var ln in orderLines)
            {
                long unitFee = 0;
                if (!isNoInstallFee)
                {
                    using var rq = Cmd(c, "SELECT install_rate_vnd FROM v7_installer_product_rates WHERE employee_id=$e AND product_id=$p AND deleted_at IS NULL", ("$e", empId.Value), ("$p", ln.ProductId));
                    var rateVal = rq.ExecuteScalar();
                    unitFee = rateVal is not null ? Convert.ToInt64(rateVal) : Scalar(c, "SELECT technical_fee_vnd FROM products WHERE id=$p", ("$p", ln.ProductId));
                }
                Run(c, "UPDATE v7_order_lines SET installer_fee_vnd=$fee WHERE id=$lid", ("$fee", unitFee), ("$lid", ln.LineId));
                totalFee += unitFee * ln.Qty;
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(installerName))
            {
                throw new InvalidOperationException(partner
                    ? "Bắt buộc phải chọn hoặc nhập tên Hãng lắp đặt."
                    : "Cần chọn nhân sự lắp đặt hoặc nhập tên Đơn vị lắp đặt.");
            }
            Run(c, "UPDATE v7_order_lines SET installer_fee_vnd=0 WHERE order_id=$o AND deleted_at IS NULL", ("$o", id));
        }

        var nextSt = curSt == "REPORTED" ? "REPORTED" : "DISPATCHED";
        Run(c, "UPDATE v7_orders SET status=$st,source=$s,installer=$i,installer_employee_id=$emp,installer_fee_vnd=$fee,deduct_stock=$deduct WHERE id=$id",
            ("$st", nextSt), ("$s", partner ? "PARTNER" : "INTERNAL"), ("$i", installerName), ("$emp", empId), ("$fee", totalFee), ("$deduct", effectiveDeduct ? 1 : 0), ("$id", id));
        Event(c, id, actor, "DISPATCHED");
    }

    public void Dispatch(long actor, long id, bool partner, string installer, long? installerEmployeeId = null, bool? deductStock = null, long? warehouseId = null)
    {
        Tx(actor, c => {
            Role(c, actor, "ADMIN", "MANAGER", "CSKH", "WAREHOUSE", "ACCOUNTANT");
            ApplyDispatchInternal(c, actor, id, partner, installer, installerEmployeeId, deductStock, warehouseId);
            return 0;
        });
    }

    public void UpdateOrderInfo(
        long actor,
        long id,
        string contactName,
        string customerPhone,
        string installAddress,
        string installAt,
        long durationMonths,
        string notes,
        bool cod,
        long? warehouseId,
        bool partner,
        string installer,
        long? installerEmployeeId,
        bool deductStock,
        long? sellerRecordId = null,
        string? saleSource = null,
        bool? noInstallFee = null,
        IReadOnlyList<(long LineId, long UnitPrice)>? customLinePrices = null,
        bool? recordSupplierDebt = null,
        IReadOnlyList<(long LineId, long? SupplierId, long? CustomCostVnd, bool? IsCustomCost)>? customLineSupplierCosts = null)
    {
        Tx(actor, c => {
            Role(c, actor, "ADMIN", "MANAGER", "CSKH", "WAREHOUSE", "ACCOUNTANT", "SELLER");
            GroupPriceResolver.EnsureRenewalSupplierSchema(c);
            var st = Status(c, id);
            if (st is "COMPLETED" or "CANCELLED") throw new InvalidOperationException("Đơn hàng đã hoàn thành hoặc đã hủy, không thể thay đổi.");
            if (partner && string.IsNullOrWhiteSpace(installer) && !(installerEmployeeId is > 0) && !(customLineSupplierCosts?.Any(x => x.SupplierId is > 0) == true))
                throw new InvalidOperationException("Khi chọn nguồn 'Nhà cung cấp / Hãng lắp đặt', vui lòng nhập tên Hãng / Nhà cung cấp.");

            var custId = Scalar(c, "SELECT customer_id FROM v7_orders WHERE id=$id", ("$id", id));
            var oldNoInstall = Scalar(c, "SELECT COALESCE(no_install_fee, 0) FROM v7_orders WHERE id=$id", ("$id", id)) == 1;
            var oldDur = Scalar(c, "SELECT COALESCE(duration_months, 12) FROM v7_orders WHERE id=$id", ("$id", id));
            var oldRecSupDebt = Scalar(c, "SELECT COALESCE(record_supplier_debt, 1) FROM v7_orders WHERE id=$id", ("$id", id)) == 1;
            var effRecSupDebt = recordSupplierDebt ?? oldRecSupDebt;
            var effDur = durationMonths > 0 ? durationMonths : 12;
            var effectiveNoInstall = noInstallFee ?? oldNoInstall;
            var (resolvedSellerId, resolvedSrc) = ResolveOrderSeller(c, custId, actor, sellerRecordId, saleSource);

            var effInstallerText = (installer ?? "").Trim();
            if (partner && string.IsNullOrWhiteSpace(effInstallerText) && customLineSupplierCosts is { Count: > 0 })
            {
                var firstSup = customLineSupplierCosts.Select(x => x.SupplierId).FirstOrDefault(s => s is > 0);
                if (firstSup is > 0)
                    effInstallerText = Str(c, "SELECT COALESCE(name,'') FROM suppliers WHERE id=$s", ("$s", firstSup.Value));
            }

            Run(c, @"UPDATE v7_orders SET
                contact_name=$contact,
                customer_phone=$phone,
                install_address=$addr,
                install_at=$at,
                duration_months=$dur,
                notes=$notes,
                collect_on_delivery=$cod,
                deduct_stock=$deduct,
                no_install_fee=$noInst,
                source=$source,
                record_supplier_debt=$recSup,
                seller_record_id=COALESCE($sellerRec, seller_record_id),
                sale_source=CASE WHEN $src<>'' THEN $src ELSE sale_source END
                WHERE id=$id",
                ("$contact", (contactName ?? "").Trim()),
                ("$phone", (customerPhone ?? "").Trim()),
                ("$addr", (installAddress ?? "").Trim()),
                ("$at", FormatInstallDateTime(installAt)),
                ("$dur", effDur),
                ("$notes", (notes ?? "").Trim()),
                ("$cod", cod ? 1 : 0),
                ("$deduct", deductStock ? 1 : 0),
                ("$noInst", effectiveNoInstall ? 1 : 0),
                ("$source", partner ? "PARTNER" : "INTERNAL"),
                ("$recSup", effRecSupDebt ? 1 : 0),
                ("$sellerRec", resolvedSellerId),
                ("$src", resolvedSrc),
                ("$id", id));

            var priceMap = (customLinePrices ?? []).Where(x => x.LineId > 0 && x.UnitPrice >= 0).ToDictionary(x => x.LineId, x => x.UnitPrice);
            var modeOrDurChanged = (noInstallFee.HasValue && noInstallFee.Value != oldNoInstall) || (effDur != oldDur);
            if (priceMap.Count > 0 || modeOrDurChanged)
            {
                var orderLines = new List<(long LineId, long ProductId, long Qty, long CurPrice)>();
                using (var lq = Cmd(c, "SELECT id, product_id, quantity, unit_price_vnd FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL", ("$o", id)))
                using (var lr = lq.ExecuteReader())
                {
                    while (lr.Read())
                        orderLines.Add((lr.GetInt64(0), lr.GetInt64(1), lr.GetInt64(2), lr.GetInt64(3)));
                }

                long newTotalPrice = 0;
                foreach (var ln in orderLines)
                {
                    long newUnitPrice;
                    if (modeOrDurChanged)
                    {
                        newUnitPrice = QuoteOrderPrice(c, custId, ln.ProductId, includeInstallPrice: !effectiveNoInstall, durationMonths: effDur).Price;
                        if (!modeOrDurChanged && priceMap.TryGetValue(ln.LineId, out var cp)) newUnitPrice = cp;
                    }
                    else if (priceMap.TryGetValue(ln.LineId, out var cp))
                    {
                        newUnitPrice = cp;
                    }
                    else
                    {
                        newUnitPrice = ln.CurPrice;
                    }
                    Run(c, "UPDATE v7_order_lines SET unit_price_vnd=$p WHERE id=$lid", ("$p", newUnitPrice), ("$lid", ln.LineId));
                    newTotalPrice += newUnitPrice * ln.Qty;
                }
                Run(c, "UPDATE v7_orders SET unit_price_vnd=$total WHERE id=$id", ("$total", newTotalPrice), ("$id", id));
            }

            if (effectiveNoInstall)
            {
                Run(c, "UPDATE v7_order_lines SET installer_fee_vnd=0 WHERE order_id=$o AND deleted_at IS NULL", ("$o", id));
                Run(c, "UPDATE v7_orders SET installer_fee_vnd=0 WHERE id=$id", ("$id", id));
            }

            if (partner && !deductStock)
            {
                var supCostMap = (customLineSupplierCosts ?? []).Where(x => x.LineId > 0).ToDictionary(x => x.LineId, x => x);
                var dbLinesForCost = new List<(long LineId, long ProdId, long Qty, long CurCost, long CurSupId, bool CurCustom)>();
                using (var lqC = Cmd(c, "SELECT id, product_id, quantity, COALESCE(unit_cost_snapshot_vnd,0), COALESCE(supplier_id,0), COALESCE(is_custom_cost,0) FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL", ("$o", id)))
                using (var lrC = lqC.ExecuteReader())
                {
                    while (lrC.Read())
                        dbLinesForCost.Add((lrC.GetInt64(0), lrC.GetInt64(1), lrC.GetInt64(2), lrC.GetInt64(3), lrC.GetInt64(4), lrC.GetInt64(5) == 1));
                }
                long newTotalCost = 0;
                foreach (var lnC in dbLinesForCost)
                {
                    supCostMap.TryGetValue(lnC.LineId, out var sc);
                    var explicitSup = sc.LineId > 0 && sc.SupplierId.HasValue
                        ? (sc.SupplierId.Value > 0 ? sc.SupplierId : null)
                        : (lnC.CurSupId > 0 ? lnC.CurSupId : (long?)null);
                    var sq = GroupPriceResolver.ResolvePartnerOrderSupplierAndCost(c, null, lnC.ProdId, VnDateTimeHelper.TodayVn, explicitSup, effInstallerText);
                    var nextSupId = explicitSup is > 0 ? explicitSup.Value : (sq.SupplierId ?? 0);
                    long nextCost;
                    bool nextIsCust;
                    if (!effRecSupDebt)
                    {
                        nextCost = 0;
                        nextIsCust = false;
                    }
                    else if (sc.LineId > 0 && sc.CustomCostVnd is >= 0)
                    {
                        nextCost = sc.CustomCostVnd.Value;
                        nextIsCust = sc.IsCustomCost ?? (nextCost != sq.UnitCostVnd);
                    }
                    else if (lnC.CurCustom)
                    {
                        nextCost = lnC.CurCost;
                        nextIsCust = true;
                    }
                    else
                    {
                        nextCost = sq.UnitCostVnd;
                        nextIsCust = false;
                    }
                    Run(c, "UPDATE v7_order_lines SET supplier_id=$sup, unit_cost_snapshot_vnd=$cost, is_custom_cost=$cust WHERE id=$lid",
                        ("$sup", nextSupId > 0 ? nextSupId : null), ("$cost", nextCost), ("$cust", nextIsCust ? 1 : 0), ("$lid", lnC.LineId));
                    newTotalCost += nextCost * lnC.Qty;
                }
                Run(c, "UPDATE v7_orders SET unit_cost_snapshot_vnd=$cost WHERE id=$id", ("$cost", newTotalCost), ("$id", id));
            }
            else if (!deductStock)
            {
                Run(c, "UPDATE v7_order_lines SET supplier_id=NULL, unit_cost_snapshot_vnd=0, is_custom_cost=0 WHERE order_id=$o AND deleted_at IS NULL", ("$o", id));
                Run(c, "UPDATE v7_orders SET unit_cost_snapshot_vnd=0 WHERE id=$id", ("$id", id));
            }

            if (warehouseId is > 0 && Scalar(c, "SELECT COUNT(*) FROM warehouses WHERE id=$w AND deleted_at IS NULL", ("$w", warehouseId.Value)) > 0)
            {
                var nextSt = st == "PENDING" ? "APPROVED" : st;
                Run(c, "UPDATE v7_orders SET status=$st,warehouse_id=$w WHERE id=$id", ("$st", nextSt), ("$w", warehouseId.Value), ("$id", id));
            }
            if ((installerEmployeeId is > 0) || !string.IsNullOrWhiteSpace(effInstallerText))
            {
                ApplyDispatchInternal(c, actor, id, partner, effInstallerText, installerEmployeeId, deductStock, warehouseId);
            }

            Event(c, id, actor, "UPDATED_INFO");
            return 0;
        });
    }

    public void Report(long actor, long id, string imei, string plateNo = "", string vinNo = "")
    {
        using var c = Open();
        using var q = Cmd(c, @"SELECT l.id FROM v7_order_lines l JOIN products p ON p.id=l.product_id
            WHERE l.order_id=$o AND l.deleted_at IS NULL AND p.is_serialized=1 ORDER BY l.id", ("$o", id));
        using var r = q.ExecuteReader();
        var lineIds = new List<long>();
        while (r.Read()) lineIds.Add(r.GetInt64(0));
        r.Close();

        var imeis = (imei ?? "").Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var plates = (plateNo ?? "").Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var vins = (vinNo ?? "").Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var reports = new List<V7OrderLineReport>();
        for (int i = 0; i < lineIds.Count; i++)
        {
            var m = i < imeis.Length ? imeis[i] : "";
            var pl = i < plates.Length ? plates[i] : (plates.Length == 1 ? plates[0] : "");
            var vn = i < vins.Length ? vins[i] : (vins.Length == 1 ? vins[0] : "");
            reports.Add(new V7OrderLineReport(lineIds[i], m, pl, vn));
        }
        ReportLines(actor, id, reports);
    }

    public void ReportLines(long actor, long id, IReadOnlyList<V7OrderLineReport> reports, bool allowMissingImei = true)
    {
        Tx(actor, c => {
            Role(c, actor, "ADMIN", "MANAGER", "CSKH", "TECH", "INSTALLER", "WAREHOUSE", "ACCOUNTANT");
            var curSt = Status(c, id);
            if (curSt is "COMPLETED" or "CANCELLED") throw new InvalidOperationException("Đơn đã hoàn thành hoặc đã hủy.");

            using var q = Cmd(c, @"SELECT l.id,p.is_serialized,p.name FROM v7_order_lines l JOIN products p ON p.id=l.product_id
                WHERE l.order_id=$o AND l.deleted_at IS NULL ORDER BY l.id", ("$o", id));
            using var r = q.ExecuteReader();
            var dbLines = new List<(long LineId, bool IsSerialized, string ProductName)>();
            while (r.Read()) dbLines.Add((r.GetInt64(0), r.GetInt64(1) == 1, r.GetString(2)));
            r.Close();

            var reportMap = (reports ?? []).ToDictionary(x => x.LineId, x => x);
            var seenImeis = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allImeis = new List<string>();
            var allPlates = new List<string>();
            var allVins = new List<string>();

            foreach (var ln in dbLines)
            {
                if (!ln.IsSerialized) continue;
                reportMap.TryGetValue(ln.LineId, out var rep);
                var cleanImei = (rep?.Imei ?? "").Trim();
                if (string.IsNullOrWhiteSpace(cleanImei) && !allowMissingImei)
                    throw new InvalidOperationException($"Thiếu mã IMEI cho sản phẩm '{ln.ProductName}'.");
                if (!string.IsNullOrWhiteSpace(cleanImei) && !seenImeis.Add(cleanImei))
                    throw new InvalidOperationException($"Mã IMEI '{cleanImei}' bị trùng lặp trong cùng đơn hàng.");
                if (!string.IsNullOrWhiteSpace(cleanImei))
                    ValidateImeiNotActiveOrPendingOnOtherOrder(c, cleanImei, id);
                var cleanPlate = (rep?.PlateNo ?? "").Trim();
                var cleanVin = (rep?.VinNo ?? "").Trim();

                Run(c, "UPDATE v7_order_lines SET imei=$imei,plate_no=$plate,vin_no=$vin WHERE id=$lid",
                    ("$imei", string.IsNullOrWhiteSpace(cleanImei) ? null : cleanImei), ("$plate", cleanPlate), ("$vin", cleanVin), ("$lid", ln.LineId));

                if (!string.IsNullOrWhiteSpace(cleanImei)) allImeis.Add(cleanImei);
                if (!string.IsNullOrWhiteSpace(cleanPlate)) allPlates.Add(cleanPlate);
                if (!string.IsNullOrWhiteSpace(cleanVin)) allVins.Add(cleanVin);
            }

            var nextStatus = allImeis.Count > 0 ? "REPORTED" : (curSt is "PENDING" or "APPROVED" ? "DISPATCHED" : curSt);
            Run(c, "UPDATE v7_orders SET status=$st,imei=$imei,plate_no=$plate,vin_no=$vin WHERE id=$id",
                ("$st", nextStatus),
                ("$imei", allImeis.Count > 0 ? string.Join(", ", allImeis) : "CHỜ-NHẬP-IMEI"),
                ("$plate", string.Join(", ", allPlates.Distinct())),
                ("$vin", string.Join(", ", allVins.Distinct())),
                ("$id", id));
            Event(c, id, actor, "REPORTED");
            return 0;
        });
    }

    private static (long OrderId, string OrderCode, long BilledAmountVnd) GetHoldingAnonymousCompletedOrder(SqliteConnection c, long stockUnitId, long excludeOrderId)
    {
        using var cmd = Cmd(c, @"
            SELECT o.id, o.code,
                   MAX(COALESCE(o.unit_price_vnd, 0),
                       COALESCE((SELECT SUM(iv.amount_vnd) FROM invoices iv
                                 WHERE iv.v7_order_id=o.id AND iv.invoice_type='SALE'
                                   AND iv.deleted_at IS NULL AND iv.status<>'VOID'), 0))
            FROM v7_orders o
            WHERE o.id <> $excl
              AND o.deleted_at IS NULL
              AND o.status = 'COMPLETED'
              AND (
                  EXISTS (SELECT 1 FROM v7_order_lines l WHERE l.order_id=o.id AND l.stock_unit_id=$sid AND l.deleted_at IS NULL AND (l.imei IS NULL OR TRIM(l.imei)=''))
                  OR EXISTS (SELECT 1 FROM v7_stock_effects e WHERE e.order_id=o.id AND e.stock_unit_id=$sid AND e.deleted_at IS NULL)
              )
            ORDER BY o.id DESC LIMIT 1",
            ("$excl", excludeOrderId), ("$sid", stockUnitId));
        using var r = cmd.ExecuteReader();
        if (r.Read())
            return (r.GetInt64(0), r.GetString(1), r.GetInt64(2));
        return (0, "", 0);
    }

    public void Complete(long actor, long id, string? activatedDate = null)
    {
        Tx(actor, c => {
            Role(c, actor, "ADMIN", "MANAGER", "CSKH", "WAREHOUSE", "ACCOUNTANT");
            var curStatus = Status(c, id);
            if (curStatus is "COMPLETED" or "CANCELLED")
                throw new InvalidOperationException("Đơn hàng đã hoàn thành hoặc đã hủy.");

            using var q = Cmd(c, @"SELECT customer_id,warehouse_id,source,unit_price_vnd,COALESCE(installer_fee_vnd,0),
                COALESCE(installer,''),COALESCE(code,''),COALESCE(duration_months,12),COALESCE(deduct_stock,1),COALESCE(activated_at,''),COALESCE(no_install_fee,0),
                COALESCE(notes,''),COALESCE(contact_name,''),COALESCE(install_address,''),COALESCE(sale_source,''),
                COALESCE(order_kind,'INSTALL'),COALESCE(parent_consignment_order_id,0)
                FROM v7_orders WHERE id=$id", ("$id", id));
            long customer, warehouse, totalPrice, totalInstallerFee, durationMonths, parentConsignmentOrderId;
            bool deductStock, noInstallFee;
            string source, installerName, orderCode, existingActivatedAt, orderNotes, orderContact, orderAddress, orderSaleSource, orderKind;
            using (var r = q.ExecuteReader())
            {
                if (!r.Read()) throw new InvalidOperationException("Không thấy đơn.");
                customer = r.GetInt64(0);
                warehouse = r.IsDBNull(1) ? 0 : r.GetInt64(1);
                source = r.GetString(2);
                totalPrice = r.GetInt64(3);
                totalInstallerFee = r.GetInt64(4);
                installerName = r.GetString(5);
                orderCode = r.GetString(6);
                durationMonths = r.GetInt64(7) > 0 ? r.GetInt64(7) : 12;
                deductStock = r.GetInt64(8) == 1;
                existingActivatedAt = r.GetString(9);
                noInstallFee = r.GetInt64(10) == 1;
                orderNotes = r.GetString(11);
                orderContact = r.GetString(12);
                orderAddress = r.GetString(13);
                orderSaleSource = r.GetString(14);
                orderKind = r.GetString(15);
                parentConsignmentOrderId = r.GetInt64(16);
            }
            if (string.Equals(orderKind, "CONSIGNMENT", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Đơn {orderCode} là Đơn ký gửi. Vui lòng dùng mục '✅ Báo lắp / Nghiệm thu đợt này' (ghi nhận công nợ phần đã lắp) hoặc '↩ Thu hồi về kho' (cho phần trả lại).");
            }
            if (noInstallFee)
            {
                totalInstallerFee = 0;
            }

            if (source == "PARTNER" && string.IsNullOrWhiteSpace(installerName))
            {
                throw new InvalidOperationException("Đơn hàng chọn nguồn Hãng / Nhà cung cấp lắp đặt bắt buộc phải có tên Hãng / Nhà cung cấp.");
            }

            DateTime actDate = DateTime.Today;
            var rawAct = !string.IsNullOrWhiteSpace(activatedDate) ? activatedDate.Trim() : existingActivatedAt.Trim();
            if (!string.IsNullOrWhiteSpace(rawAct))
            {
                string[] actFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy HH:mm:ss"];
                if (DateTime.TryParseExact(rawAct, actFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedAct))
                    actDate = parsedAct.Date;
                else if (DateTime.TryParse(rawAct, System.Globalization.CultureInfo.GetCultureInfo("vi-VN"), System.Globalization.DateTimeStyles.None, out var parsedVi))
                    actDate = parsedVi.Date;
            }
            var actDateStr = actDate.ToString("yyyy-MM-dd");
            var expDateStr = actDate.AddMonths((int)durationMonths).ToString("yyyy-MM-dd");

            using var lq = Cmd(c, @"SELECT l.id,l.product_id,p.name,p.is_serialized,l.quantity,l.unit_price_vnd,l.unit_cost_snapshot_vnd,
                COALESCE(l.imei,''),COALESCE(l.plate_no,''),COALESCE(l.vin_no,''),COALESCE(l.installer_fee_vnd,0),COALESCE(m.product_kind,'GOODS'),COALESCE(l.activation_id,0),COALESCE(l.stock_unit_id,0)
                FROM v7_order_lines l JOIN products p ON p.id=l.product_id
                LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
                WHERE l.order_id=$o AND l.deleted_at IS NULL ORDER BY l.id", ("$o", id));
            var lines = new List<(long LineId, long ProductId, string ProductName, bool IsSerialized, long Qty, long UnitPrice, long UnitCost, string Imei, string PlateNo, string VinNo, long InstallerFee, string ProductKind, long TargetActId, long PreAssignedSid)>();
            using (var lr = lq.ExecuteReader())
            {
                while (lr.Read())
                    lines.Add((lr.GetInt64(0), lr.GetInt64(1), lr.GetString(2), lr.GetInt64(3) == 1, lr.GetInt64(4), lr.GetInt64(5), lr.GetInt64(6), lr.GetString(7), lr.GetString(8), lr.GetString(9), lr.GetInt64(10), lr.GetString(11), lr.GetInt64(12), lr.GetInt64(13)));
            }

            long? saleOutTxId = null;
            bool anyStockDeducted = false;
            bool anyExternalNoStock = false;
            var preReservedSids = lines.Where(x => x.PreAssignedSid > 0).Select(x => x.PreAssignedSid).ToHashSet();
            foreach (var ln in lines)
            {
                if (ln.IsSerialized)
                {
                    var hasImei = !string.IsNullOrWhiteSpace(ln.Imei);
                    if (hasImei)
                        ValidateImeiNotActiveOrPendingOnOtherOrder(c, ln.Imei, id);

                    long stockUnitId = 0;
                    long txWarehouse = warehouse;
                    bool recordSaleOutForUnit = false;
                    bool adoptBatchSlotWithoutSecondSaleOut = false;

                    if (hasImei)
                    {
                        var existingByImeiId = Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE UPPER(TRIM(imei))=UPPER($imei) AND deleted_at IS NULL LIMIT 1), 0)", ("$imei", ln.Imei));
                        if (existingByImeiId > 0)
                        {
                            // Mã IMEI đã được Kế toán nhập sẵn trong Kho (hoặc đang nằm trong slot CHỜ-NHẬP-IMEI / Ký gửi ẩn danh)
                            ReclaimAnonymouslyHeldStockUnitIfNeeded(c, existingByImeiId, warehouse, actor, keepConsignmentOrderId: parentConsignmentOrderId);
                            using var find = Cmd(c, "SELECT status, COALESCE(warehouse_id, $w) FROM stock_units WHERE id=$id", ("$w", warehouse), ("$id", existingByImeiId));
                            using var fr = find.ExecuteReader();
                            fr.Read();
                            var curUnitStatus = fr.GetString(0);
                            var unitWh = fr.IsDBNull(1) ? warehouse : fr.GetInt64(1);
                            fr.Close();

                            if (curUnitStatus is "IN_STOCK" or "CONSIGNED" or "TECHNICIAN")
                            {
                                // Thiết bị thực tế đang nằm trong Kho của Kế toán -> Tự động xuất đúng mã IMEI này từ Kho (kể cả khi CSKH lỡ tích Không trừ kho hay chọn DX00002/SP000019)
                                stockUnitId = existingByImeiId;
                                if (txWarehouse <= 0) txWarehouse = unitWh;
                                recordSaleOutForUnit = true;
                            }
                            else
                            {
                                // Chốt bảo vệ ERP #1 (Chống tính trùng công nợ 2 đơn):
                                // Chỉ cho phép tiếp nhận từ đơn giữ chỗ 0 ₫; nếu đơn lô của Kế toán đã ghi nhận doanh thu / công nợ (> 0 ₫) thì bắt buộc vào đúng đơn lô đó để điền BSX + IMEI!
                                var holder = GetHoldingAnonymousCompletedOrder(c, existingByImeiId, id);
                                if (holder.OrderId > 0 && holder.BilledAmountVnd > 0)
                                {
                                    throw new InvalidOperationException(
                                        $"Mã IMEI '{ln.Imei}' đã xuất bán và ghi nhận công nợ ({holder.BilledAmountVnd:N0} ₫) trong đơn lô {holder.OrderCode}. " +
                                        $"Vui lòng mở trực tiếp đơn {holder.OrderCode} để điền Biển số xe + IMEI cho dòng chờ nhập (tránh tính trùng công nợ 2 lần cho cùng 1 thiết bị).");
                                }

                                using (AuditRuntime.AllowCompletedOrderSync())
                                {
                                    Run(c, "UPDATE v7_order_lines SET stock_unit_id=NULL WHERE stock_unit_id=$sid AND order_id<>$o AND (imei IS NULL OR TRIM(imei)='')",
                                        ("$sid", existingByImeiId), ("$o", id));
                                }
                                stockUnitId = existingByImeiId;
                                adoptBatchSlotWithoutSecondSaleOut = true;
                            }
                        }
                        else if (deductStock)
                        {
                            Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE UPPER(TRIM(imei))=UPPER($imei) AND deleted_at IS NOT NULL", ("$imei", ln.Imei));

                            // Nếu Kế toán nhập kho theo số lượng (KHO-%), gán IMEI thực tế vào suất KHO-% (hỗ trợ cả cặp Nasa DX00002 -> SP000019)
                            var lnSku = Str(c, "SELECT UPPER(COALESCE(sku,'')) FROM products WHERE id=$p", ("$p", ln.ProductId));
                            var nasaSp19Id = lnSku == "DX00002"
                                ? Scalar(c, "SELECT COALESCE((SELECT id FROM products WHERE UPPER(sku)='SP000019' AND deleted_at IS NULL LIMIT 1), 0)")
                                : 0;
                            using var findSlot = Cmd(c, @"SELECT u.id, COALESCE(u.warehouse_id, $w) FROM stock_units u
                                WHERE (u.product_id=$p OR ($sp19>0 AND u.product_id=$sp19))
                                  AND u.imei LIKE 'KHO-%'
                                  AND (u.status='IN_STOCK' OR ($pkg>0 AND u.consigned_order_id=$pkg AND u.status IN ('CONSIGNED','TECHNICIAN')))
                                  AND u.deleted_at IS NULL
                                ORDER BY CASE WHEN $pkg>0 AND u.consigned_order_id=$pkg THEN 0 ELSE 1 END,
                                         CASE WHEN u.product_id=$p THEN 0 ELSE 1 END,
                                         CASE WHEN u.warehouse_id=$w THEN 0 ELSE 1 END,
                                         u.id DESC LIMIT 1",
                                ("$p", ln.ProductId), ("$sp19", nasaSp19Id), ("$w", warehouse), ("$pkg", parentConsignmentOrderId));
                            using var sr = findSlot.ExecuteReader();
                            if (sr.Read())
                            {
                                stockUnitId = sr.GetInt64(0);
                                if (txWarehouse <= 0 && !sr.IsDBNull(1)) txWarehouse = sr.GetInt64(1);
                                sr.Close();
                                Run(c, "UPDATE stock_units SET imei=$imei WHERE id=$id", ("$imei", ln.Imei), ("$id", stockUnitId));
                                recordSaleOutForUnit = true;
                            }
                            else
                            {
                                sr.Close();
                                // Chốt bảo vệ ERP #2 (Chống gõ nhầm số IMEI / Strict Inbound-First khi đơn chọn Trừ tồn kho):
                                throw new InvalidOperationException(
                                    $"Mã IMEI '{ln.Imei}' không tồn tại trong Kho nội bộ / Ký gửi / Kỹ thuật. " +
                                    $"Vui lòng kiểm tra lại xem có gõ nhầm số IMEI không, hoặc nhờ Kế toán nhập lô IMEI vào Kho trước (nếu là thiết bị ngoài / Hãng tự cấp thì tích chọn 'Không trừ tồn kho').");
                            }
                        }
                        else
                        {
                            Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE UPPER(TRIM(imei))=UPPER($imei) AND deleted_at IS NOT NULL", ("$imei", ln.Imei));
                            Run(c, "INSERT INTO stock_units(product_id,imei,status,customer_id) VALUES($p,$imei,'INSTALLED',$c)",
                                ("$p", ln.ProductId), ("$imei", ln.Imei), ("$c", customer));
                            stockUnitId = Scalar(c, "SELECT last_insert_rowid()");
                            if (source == "PARTNER")
                                Run(c, "UPDATE v7_order_lines SET stock_unit_id=$sid WHERE id=$lid", ("$sid", stockUnitId), ("$lid", ln.LineId));
                            else
                                Run(c, "UPDATE v7_order_lines SET stock_unit_id=$sid, unit_cost_snapshot_vnd=0 WHERE id=$lid", ("$sid", stockUnitId), ("$lid", ln.LineId));
                        }
                    }
                    else if (deductStock)
                    {
                        // Hoàn thành đơn trước khi biết IMEI ("CHỜ-NHẬP-IMEI" nhưng vẫn trừ tồn kho hoặc tiếp nhận suất từ Đơn ký gửi KG7):
                        if (ln.PreAssignedSid > 0)
                        {
                            var preSt = Str(c, "SELECT COALESCE((SELECT status FROM stock_units WHERE id=$id AND deleted_at IS NULL),'')", ("$id", ln.PreAssignedSid));
                            if (preSt is "IN_STOCK" or "CONSIGNED" or "TECHNICIAN")
                            {
                                stockUnitId = ln.PreAssignedSid;
                                var preWh = Scalar(c, "SELECT COALESCE(warehouse_id, $w) FROM stock_units WHERE id=$id", ("$w", warehouse), ("$id", ln.PreAssignedSid));
                                if (txWarehouse <= 0) txWarehouse = preWh;
                                recordSaleOutForUnit = true;
                            }
                        }

                        if (stockUnitId <= 0)
                        {
                            var lnSku = Str(c, "SELECT UPPER(COALESCE(sku,'')) FROM products WHERE id=$p", ("$p", ln.ProductId));
                            var nasaSp19Id = lnSku == "DX00002"
                                ? Scalar(c, "SELECT COALESCE((SELECT id FROM products WHERE UPPER(sku)='SP000019' AND deleted_at IS NULL LIMIT 1), 0)")
                                : 0;
                            using var findSlot = Cmd(c, @"SELECT u.id, COALESCE(u.warehouse_id, $w) FROM stock_units u
                                WHERE (u.product_id=$p OR ($sp19>0 AND u.product_id=$sp19))
                                  AND (u.status='IN_STOCK' OR ($pkg>0 AND u.consigned_order_id=$pkg AND u.status IN ('CONSIGNED','TECHNICIAN')))
                                  AND u.deleted_at IS NULL
                                ORDER BY CASE WHEN $pkg>0 AND u.consigned_order_id=$pkg THEN 0 ELSE 1 END,
                                         CASE WHEN u.product_id=$p THEN 0 ELSE 1 END,
                                         CASE WHEN u.warehouse_id=$w THEN 0 ELSE 1 END,
                                         CASE WHEN u.imei LIKE 'KHO-%' THEN 0 ELSE 1 END,
                                         CASE WHEN EXISTS (
                                             SELECT 1 FROM v7_order_lines lp JOIN v7_orders op ON op.id=lp.order_id
                                             WHERE UPPER(TRIM(COALESCE(lp.imei,'')))=UPPER(TRIM(u.imei))
                                               AND op.status NOT IN ('CANCELLED','COMPLETED') AND COALESCE(op.order_kind,'INSTALL')<>'CONSIGNMENT'
                                               AND op.deleted_at IS NULL AND lp.deleted_at IS NULL
                                         ) THEN 1 ELSE 0 END,
                                         u.id DESC",
                                ("$p", ln.ProductId), ("$sp19", nasaSp19Id), ("$w", warehouse), ("$pkg", parentConsignmentOrderId));
                            using var sr = findSlot.ExecuteReader();
                            while (sr.Read())
                            {
                                var candSid = sr.GetInt64(0);
                                if (preReservedSids.Contains(candSid)) continue;
                                stockUnitId = candSid;
                                if (txWarehouse <= 0 && !sr.IsDBNull(1)) txWarehouse = sr.GetInt64(1);
                                recordSaleOutForUnit = true;
                                break;
                            }
                            sr.Close();
                            if (stockUnitId <= 0)
                            {
                                throw new InvalidOperationException($"Sản phẩm '{ln.ProductName}' hiện đã hết tồn kho để trừ (Tồn = 0). Vui lòng nhập kho trước khi hoàn tất đơn có trừ tồn kho, hoặc tích chọn 'Không trừ tồn kho'.");
                            }
                        }
                    }

                    if (recordSaleOutForUnit && stockUnitId > 0)
                    {
                        if (!saleOutTxId.HasValue)
                        {
                            var txCode = "XK-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
                            Run(c, "INSERT INTO inventory_transactions(code,movement_type,warehouse_id,customer_id,actor_user_id,notes) VALUES($code,'SALE_OUT',$w,$c,$actor,'Xuất lắp đặt đơn V7')",
                                ("$code", txCode), ("$w", txWarehouse > 0 ? txWarehouse : null), ("$c", customer), ("$actor", actor));
                            saleOutTxId = Scalar(c, "SELECT last_insert_rowid()");
                        }

                        var isReturnedUnit = Scalar(c, @"SELECT COUNT(*) FROM stock_units u
                            JOIN suppliers s ON s.id=u.supplier_id
                            LEFT JOIN supplier_groups sg ON sg.id=s.group_id
                            WHERE u.id=$sid
                              AND (UPPER(COALESCE(sg.code,''))='HOANTRA'
                                   OR LOWER(COALESCE(s.name,'')) LIKE '%hoàn trả%'
                                   OR LOWER(COALESCE(sg.name,'')) LIKE '%hoàn trả%')",
                            ("$sid", stockUnitId)) > 0;
                        var stockProdId = Scalar(c, "SELECT COALESCE((SELECT product_id FROM stock_units WHERE id=$sid), $p)", ("$sid", stockUnitId), ("$p", ln.ProductId));
                        var resolvedUnitCost = stockProdId != ln.ProductId
                            ? QuoteOrderPrice(c, customer, stockProdId, includeInstallPrice: !noInstallFee, durationMonths: durationMonths).Cost
                            : ln.UnitCost;
                        var effectiveLineCost = isReturnedUnit ? 0 : resolvedUnitCost;

                        Run(c, "INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd) VALUES($t,$s,$p,$cost)",
                            ("$t", saleOutTxId.Value), ("$s", stockUnitId), ("$p", stockProdId), ("$cost", effectiveLineCost));

                        var prevKgOrderId = Scalar(c, "SELECT COALESCE(consigned_order_id, 0) FROM stock_units WHERE id=$sid", ("$sid", stockUnitId));
                        Run(c, "UPDATE stock_units SET status='INSTALLED',warehouse_id=NULL,customer_id=$c,employee_id=NULL,updated_at=CURRENT_TIMESTAMP WHERE id=$id AND status IN ('IN_STOCK','CONSIGNED','TECHNICIAN')",
                            ("$c", customer), ("$id", stockUnitId));
                        if (Scalar(c, "SELECT changes()") != 1) throw new InvalidOperationException($"Không thể trừ tồn kho sản phẩm '{ln.ProductName}'.");
                        if (prevKgOrderId > 0)
                        {
                            MarkConsignmentUnitInstalled(c, prevKgOrderId, stockUnitId, id, ln.Imei, ln.PlateNo, ln.VinNo);
                        }
                        UpsertStockEffect(c, id, stockUnitId);
                        Run(c, "UPDATE v7_order_lines SET product_id=$sp, stock_unit_id=$sid, unit_cost_snapshot_vnd=$cost WHERE id=$lid",
                            ("$sp", stockProdId), ("$sid", stockUnitId), ("$cost", effectiveLineCost), ("$lid", ln.LineId));
                        if (stockProdId != ln.ProductId && lines.Count == 1)
                        {
                            Run(c, "UPDATE v7_orders SET product_id=$sp WHERE id=$oid", ("$sp", stockProdId), ("$oid", id));
                        }
                        anyStockDeducted = true;
                    }
                    else if (adoptBatchSlotWithoutSecondSaleOut && stockUnitId > 0)
                    {
                        var stockProdId = Scalar(c, "SELECT COALESCE((SELECT product_id FROM stock_units WHERE id=$sid), $p)", ("$sid", stockUnitId), ("$p", ln.ProductId));
                        Run(c, "UPDATE stock_units SET status='INSTALLED',warehouse_id=NULL,customer_id=$c,employee_id=NULL,updated_at=CURRENT_TIMESTAMP WHERE id=$id",
                            ("$c", customer), ("$id", stockUnitId));
                        if (Scalar(c, "SELECT COUNT(*) FROM v7_stock_effects WHERE stock_unit_id=$sid AND order_id<>$o", ("$sid", stockUnitId), ("$o", id)) > 0)
                            DetachStockEffectToArchive(c, stockUnitId, actor);
                        UpsertStockEffect(c, id, stockUnitId);
                        Run(c, "UPDATE v7_order_lines SET product_id=$sp, stock_unit_id=$sid, unit_cost_snapshot_vnd=0 WHERE id=$lid",
                            ("$sp", stockProdId), ("$sid", stockUnitId), ("$lid", ln.LineId));
                        if (stockProdId != ln.ProductId && lines.Count == 1)
                        {
                            Run(c, "UPDATE v7_orders SET product_id=$sp WHERE id=$oid", ("$sp", stockProdId), ("$oid", id));
                        }
                    }

                    // Nếu dòng đã có IMEI thì kích hoạt lên bảng Thiết bị (activations) ngay (nếu đã chọn sẵn xe khai báo trước thì nâng cấp bản ghi xe đó, tránh tạo trùng)
                    if (hasImei && stockUnitId > 0)
                    {
                        var actProdId = Scalar(c, "SELECT COALESCE((SELECT product_id FROM stock_units WHERE id=$sid), $p)", ("$sid", stockUnitId), ("$p", ln.ProductId));
                        var preActId = ln.TargetActId > 0
                            ? Scalar(c, "SELECT COALESCE((SELECT id FROM activations WHERE id=$aid AND COALESCE(is_pre_declared,0)=1 AND deleted_at IS NULL LIMIT 1), 0)", ("$aid", ln.TargetActId))
                            : 0;
                        if (preActId > 0)
                        {
                            var oldPlaceholderUnit = Scalar(c, "SELECT COALESCE(stock_unit_id,0) FROM activations WHERE id=$aid", ("$aid", preActId));
                            Run(c, @"UPDATE activations
                                SET v7_order_id=$o, stock_unit_id=$s, customer_id=$c, product_id=$p,
                                    plate_no=CASE WHEN $plate<>'' THEN $plate ELSE plate_no END,
                                    vin_no=CASE WHEN $vin<>'' THEN $vin ELSE vin_no END,
                                    activated_at=$act, expires_at=$exp, is_pre_declared=0, status='ACTIVE', updated_at=datetime('now')
                                WHERE id=$aid",
                                ("$o", id), ("$s", stockUnitId), ("$c", customer), ("$p", actProdId),
                                ("$plate", ln.PlateNo), ("$vin", ln.VinNo), ("$act", actDateStr), ("$exp", expDateStr), ("$aid", preActId));
                            if (oldPlaceholderUnit > 0 && oldPlaceholderUnit != stockUnitId)
                            {
                                Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id, deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=$uid AND imei LIKE 'CHO-LAP-%'",
                                    ("$uid", oldPlaceholderUnit));
                            }
                        }
                        else
                        {
                            Run(c, @"INSERT INTO activations(v7_order_id,stock_unit_id,customer_id,product_id,plate_no,vin_no,activated_at,expires_at,is_pre_declared,status)
                                VALUES($o,$s,$c,$p,$plate,$vin,$act,$exp,0,'ACTIVE')",
                                ("$o", id), ("$s", stockUnitId), ("$c", customer), ("$p", actProdId), ("$plate", ln.PlateNo), ("$vin", ln.VinNo), ("$act", actDateStr), ("$exp", expDateStr));
                            var createdActId = Scalar(c, "SELECT last_insert_rowid()");
                            Run(c, "UPDATE v7_order_lines SET activation_id=$aid WHERE id=$lid", ("$aid", createdActId), ("$lid", ln.LineId));
                        }
                    }
                }
                else if (deductStock && ln.ProductKind == "GOODS")
                {
                    // Sản phẩm hàng hóa quản lý theo số lượng: trừ tồn kho tại kho đã chọn (hoặc kho đang có tồn)
                    long targetWh = warehouse;
                    long locId = 0;
                    if (targetWh > 0)
                    {
                        locId = Scalar(c, @"SELECT l.id FROM warehouse_locations l
                            WHERE l.warehouse_id=$w AND l.is_active=1 AND l.deleted_at IS NULL
                            ORDER BY CASE WHEN (SELECT COALESCE(SUM(delta_qty),0) FROM quantity_movements q WHERE q.product_id=$p AND q.warehouse_id=$w AND q.location_id=l.id AND q.deleted_at IS NULL) >= $q THEN 0 ELSE 1 END,
                                     CASE WHEN l.code='MAIN' THEN 0 ELSE 1 END, l.id LIMIT 1",
                            ("$w", targetWh), ("$p", ln.ProductId), ("$q", ln.Qty));
                    }
                    var curQty = (targetWh > 0 && locId > 0)
                        ? Scalar(c, "SELECT COALESCE(SUM(delta_qty),0) FROM quantity_movements WHERE product_id=$p AND warehouse_id=$w AND location_id=$l AND deleted_at IS NULL",
                            ("$p", ln.ProductId), ("$w", targetWh), ("$l", locId))
                        : 0;
                    if (curQty < ln.Qty)
                    {
                        // Tìm vị trí kho bất kỳ còn đủ tồn khả dụng của sản phẩm này
                        using var findLoc = Cmd(c, @"SELECT warehouse_id, location_id, COALESCE(SUM(delta_qty),0) AS bal
                            FROM quantity_movements WHERE product_id=$p AND deleted_at IS NULL
                            GROUP BY warehouse_id, location_id
                            HAVING bal >= $q
                            ORDER BY CASE WHEN warehouse_id=$w THEN 0 ELSE 1 END, bal DESC LIMIT 1",
                            ("$p", ln.ProductId), ("$q", ln.Qty), ("$w", warehouse));
                        using var lrLoc = findLoc.ExecuteReader();
                        if (lrLoc.Read())
                        {
                            targetWh = lrLoc.GetInt64(0);
                            locId = lrLoc.GetInt64(1);
                            curQty = lrLoc.GetInt64(2);
                        }
                    }
                    if (locId > 0 && curQty >= ln.Qty)
                    {
                        Run(c, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,ref_type,ref_id,note,actor_user_id)
                            VALUES('Q-'||lower(hex(randomblob(8))),$p,$w,$l,$d,'ISSUE','V7_ORDER',$o,'Xuất theo đơn hàng SO',$u)",
                            ("$p", ln.ProductId), ("$w", targetWh), ("$l", locId), ("$d", -ln.Qty), ("$o", id), ("$u", actor));
                    }
                    else
                    {
                        throw new InvalidOperationException($"Sản phẩm '{ln.ProductName}' không đủ số lượng tồn kho để xuất (Tồn: {curQty}, Cần xuất: {ln.Qty}).");
                    }
                }
            }

            // Tự động tạo hóa đơn công nợ SALE gồm đầy đủ các dòng sản phẩm, thông tin IMEI/Biển số và Ghi chú đơn lắp đặt
            var invoiceNo = "HD-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
            var baseInvNote = noInstallFee ? $"Đơn hàng {orderCode} (Không tính công lắp — Giá chưa lắp)" : $"Đơn hàng lắp đặt {orderCode}";
            var invNoteSegs = new List<string> { baseInvNote };
            var serializedLines = lines.Where(x => x.IsSerialized).ToList();
            if (serializedLines.Count > 0)
            {
                var vehSummary = string.Join("; ", serializedLines.Select(v =>
                {
                    var im = v.Imei.Trim();
                    var pl = v.PlateNo.Trim();
                    if (!string.IsNullOrWhiteSpace(im) && !string.IsNullOrWhiteSpace(pl)) return $"IMEI: {im} · Biển số: {pl}";
                    if (!string.IsNullOrWhiteSpace(im)) return $"IMEI: {im}";
                    if (!string.IsNullOrWhiteSpace(pl)) return $"Chưa nhập IMEI · Biển số: {pl}";
                    return "Chưa nhập IMEI";
                }));
                invNoteSegs.Add($"Thiết bị: {vehSummary} (Hạn: {actDateStr} → {expDateStr})");
            }
            if (!string.IsNullOrWhiteSpace(orderContact)) invNoteSegs.Add($"Chủ xe/KH: {orderContact.Trim()}");
            if (!string.IsNullOrWhiteSpace(orderAddress)) invNoteSegs.Add($"Đ/c: {orderAddress.Trim()}");
            if (!string.IsNullOrWhiteSpace(orderSaleSource)) invNoteSegs.Add($"NV bán hàng: {orderSaleSource.Trim()}");
            if (!string.IsNullOrWhiteSpace(orderNotes)) invNoteSegs.Add($"Ghi chú: {orderNotes.Trim()}");
            var invNotes = string.Join(" · ", invNoteSegs);

            var lineDescPrefix = noInstallFee ? "Thiết bị (Không tính công lắp)" : "Thiết bị & lắp đặt";
            Run(c, @"INSERT INTO invoices(invoice_no,invoice_type,customer_id,v7_order_id,issued_at,due_at,amount_vnd,notes)
                VALUES($no,'SALE',$c,$o,datetime('now','+7 hours'),date('now','+7 hours','+30 days'),$price,$notes)",
                ("$no", invoiceNo), ("$c", customer), ("$o", id), ("$price", totalPrice), ("$notes", invNotes));
            var invoiceId = Scalar(c, "SELECT last_insert_rowid()");
            foreach (var grp in lines.GroupBy(x => (x.ProductId, x.ProductName, x.UnitPrice)))
            {
                var grpVeh = grp.Where(x => x.IsSerialized).Select(v =>
                {
                    var im = v.Imei.Trim();
                    var pl = v.PlateNo.Trim();
                    if (!string.IsNullOrWhiteSpace(im) && !string.IsNullOrWhiteSpace(pl)) return $"IMEI: {im} · BS: {pl}";
                    if (!string.IsNullOrWhiteSpace(im)) return $"IMEI: {im}";
                    if (!string.IsNullOrWhiteSpace(pl)) return $"Chưa nhập IMEI · BS: {pl}";
                    return "";
                }).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
                var lineDesc = grpVeh.Count > 0
                    ? $"{lineDescPrefix}: {grp.Key.ProductName} — {string.Join("; ", grpVeh)}"
                    : $"{lineDescPrefix}: {grp.Key.ProductName}";
                Run(c, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$desc,$p,$q,$price)",
                    ("$i", invoiceId), ("$desc", lineDesc), ("$p", grp.Key.ProductId), ("$q", grp.Sum(x => x.Qty)), ("$price", grp.Key.UnitPrice));
            }

            // Tự động tạo chứng từ công nợ chi phí công kỹ thuật lắp đặt (SERVICE) nếu đơn có công lắp > 0
            if (totalInstallerFee > 0)
            {
                var srvNo = "CL-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                var partnerLabel = !string.IsNullOrWhiteSpace(installerName) ? installerName : "Nhân sự lắp đặt";
                Run(c, @"INSERT INTO invoices(invoice_no,invoice_type,v7_order_id,issued_at,due_at,amount_vnd,notes)
                    VALUES($no,'SERVICE',$o,datetime('now','+7 hours'),date('now','+7 hours','+15 days'),$fee,$notes)",
                    ("$no", srvNo), ("$o", id), ("$fee", totalInstallerFee), ("$notes", $"{partnerLabel} — Công lắp đặt đơn {orderCode}"));
                var srvInvId = Scalar(c, "SELECT last_insert_rowid()");
                foreach (var grp in lines.Where(x => x.InstallerFee > 0).GroupBy(x => (x.ProductId, x.ProductName, x.InstallerFee)))
                {
                    Run(c, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$desc,$p,$q,$price)",
                        ("$i", srvInvId), ("$desc", $"Công lắp đặt ({orderCode}): {grp.Key.ProductName}"), ("$p", grp.Key.ProductId), ("$q", grp.Sum(x => x.Qty)), ("$price", grp.Key.InstallerFee));
                }
            }

            var finalOrderCost = Scalar(c, "SELECT COALESCE(SUM(quantity * unit_cost_snapshot_vnd), 0) FROM v7_order_lines WHERE order_id=$id AND deleted_at IS NULL", ("$id", id));
            var effectiveFinalDeduct = anyStockDeducted || (deductStock && !anyExternalNoStock && lines.Any(x => !x.IsSerialized && x.ProductKind == "GOODS"));
            Run(c, "UPDATE v7_orders SET deduct_stock=$ded, unit_cost_snapshot_vnd=$cost, status='COMPLETED',activated_at=$act,completed_at=CURRENT_TIMESTAMP WHERE id=$id",
                ("$ded", effectiveFinalDeduct ? 1 : 0), ("$cost", finalOrderCost), ("$act", actDateStr), ("$id", id));

            // Tự động treo / đồng bộ Chứng từ Công nợ Phải trả NCC (LNCC-... · PURCHASE) nếu là đơn Hãng / NCC đi lắp & Không trừ tồn kho
            GroupPriceResolver.SyncPartnerOrderSupplierInvoices(c, null, id, actor, IsMainDeveloper(c, actor));

            Event(c, id, actor, "COMPLETED");
            return 0;
        });
        DemoDb.NotifyDevicesChanged();
    }

    public int SupplementCompletedOrderImeis(long actor, long id, IReadOnlyList<V7OrderLineReport> reports, string? activatedDate = null, string? customExpiresDate = null, string? notes = null)
    {
        var newlyActivated = Tx(actor, c => {
            Role(c, actor, "ADMIN", "MANAGER", "CSKH", "TECH", "INSTALLER", "WAREHOUSE", "ACCOUNTANT", "SELLER");
            if (Status(c, id) != "COMPLETED")
                throw new InvalidOperationException("Chức năng bổ sung IMEI / cập nhật ghi chú sau chỉ áp dụng cho đơn hàng đã hoàn thành.");

            using var q = Cmd(c, @"SELECT customer_id, COALESCE(warehouse_id, 0), source, COALESCE(duration_months, 12), COALESCE(deduct_stock, 1), COALESCE(activated_at, ''), COALESCE(code, ''), COALESCE(notes, ''),
                CASE WHEN EXISTS(SELECT 1 FROM invoices iv WHERE iv.v7_order_id=v7_orders.id AND iv.deleted_at IS NULL AND COALESCE(iv.is_locked,0)=1) THEN 1 ELSE 0 END
                FROM v7_orders WHERE id=$id", ("$id", id));
            long customer, warehouse, durationMonths;
            bool deductStock, isAccLocked;
            string source, existingActivatedAt, orderCode, oldOrderNotes;
            using (var r = q.ExecuteReader())
            {
                if (!r.Read()) throw new InvalidOperationException("Không thấy đơn.");
                customer = r.GetInt64(0);
                warehouse = r.GetInt64(1);
                source = r.GetString(2);
                durationMonths = r.GetInt64(3) > 0 ? r.GetInt64(3) : 12;
                deductStock = r.GetInt64(4) == 1;
                existingActivatedAt = r.GetString(5);
                orderCode = r.GetString(6);
                oldOrderNotes = r.GetString(7);
                isAccLocked = r.GetInt64(8) == 1;
            }

            string[] actFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy HH:mm:ss"];
            DateTime actDate = DateTime.Today;
            var rawAct = !string.IsNullOrWhiteSpace(activatedDate) ? activatedDate.Trim() : existingActivatedAt.Trim();
            if (!string.IsNullOrWhiteSpace(rawAct))
            {
                if (DateTime.TryParseExact(rawAct, actFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedAct))
                    actDate = parsedAct.Date;
                else if (DateTime.TryParse(rawAct, System.Globalization.CultureInfo.GetCultureInfo("vi-VN"), System.Globalization.DateTimeStyles.None, out var parsedVi))
                    actDate = parsedVi.Date;
            }
            var actDateStr = actDate.ToString("yyyy-MM-dd");
            DateTime? explicitExpDate = null;
            if (!string.IsNullOrWhiteSpace(customExpiresDate) && DateTime.TryParseExact(customExpiresDate.Trim(), actFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var pCustomExp))
                explicitExpDate = pCustomExp.Date;
            var expDateStr = (explicitExpDate ?? actDate.AddMonths((int)durationMonths)).ToString("yyyy-MM-dd");

            using var lq = Cmd(c, @"SELECT l.id, l.product_id, p.name, p.is_serialized, COALESCE(l.imei,''), COALESCE(l.plate_no,''), COALESCE(l.vin_no,''), COALESCE(l.stock_unit_id, 0)
                FROM v7_order_lines l JOIN products p ON p.id=l.product_id
                WHERE l.order_id=$o AND l.deleted_at IS NULL ORDER BY l.id", ("$o", id));
            var dbLines = new List<(long LineId, long ProductId, string ProductName, bool IsSerialized, string OldImei, string OldPlate, string OldVin, long StockUnitId)>();
            using (var lr = lq.ExecuteReader())
            {
                while (lr.Read())
                    dbLines.Add((lr.GetInt64(0), lr.GetInt64(1), lr.GetString(2), lr.GetInt64(3) == 1, lr.GetString(4), lr.GetString(5), lr.GetString(6), lr.GetInt64(7)));
            }

            var reportMap = (reports ?? []).ToDictionary(x => x.LineId, x => x);
            var seenImeis = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allImeis = new List<string>();
            var allPlates = new List<string>();
            var allVins = new List<string>();
            int activatedCount = 0;

            foreach (var ln in dbLines)
            {
                if (!ln.IsSerialized) continue;
                reportMap.TryGetValue(ln.LineId, out var rep);
                var cleanImei = (rep?.Imei ?? ln.OldImei).Trim();
                var cleanPlate = (rep?.PlateNo ?? ln.OldPlate).Trim();
                var cleanVin = (rep?.VinNo ?? ln.OldVin).Trim();

                if (!string.IsNullOrWhiteSpace(cleanImei) && !seenImeis.Add(cleanImei))
                    throw new InvalidOperationException($"Mã IMEI '{cleanImei}' bị trùng lặp trong cùng đơn hàng.");

                if (string.IsNullOrWhiteSpace(cleanImei))
                {
                    Run(c, "UPDATE v7_order_lines SET plate_no=$plate, vin_no=$vin WHERE id=$lid",
                        ("$plate", cleanPlate), ("$vin", cleanVin), ("$lid", ln.LineId));
                    if (!string.IsNullOrWhiteSpace(cleanPlate)) allPlates.Add(cleanPlate);
                    if (!string.IsNullOrWhiteSpace(cleanVin)) allVins.Add(cleanVin);
                    continue;
                }

                long stockUnitId = ln.StockUnitId;
                if (stockUnitId <= 0 && !string.IsNullOrWhiteSpace(ln.OldImei))
                {
                    stockUnitId = Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE imei=$imei AND deleted_at IS NULL LIMIT 1), 0)", ("$imei", ln.OldImei));
                }

                var existingActId = stockUnitId > 0
                    ? Scalar(c, "SELECT COALESCE((SELECT id FROM activations WHERE stock_unit_id=$sid AND deleted_at IS NULL LIMIT 1), 0)", ("$sid", stockUnitId))
                    : 0;

                if (existingActId > 0 && stockUnitId > 0)
                {
                    // Đã từng kích hoạt, cập nhật lại biển số / thông tin phụ / ngày kích hoạt / ngày hết hạn hoặc sửa mã IMEI
                    var oldActExp = Str(c, "SELECT COALESCE(expires_at,'') FROM activations WHERE id=$aid", ("$aid", existingActId));
                    var oldActRenCnt = Scalar(c, "SELECT COALESCE(renewal_count,0) FROM activations WHERE id=$aid", ("$aid", existingActId));
                    var nextActExp = explicitExpDate.HasValue
                        ? expDateStr
                        : (oldActRenCnt > 0 && !string.IsNullOrWhiteSpace(oldActExp) ? oldActExp : expDateStr);

                    if (!string.Equals(cleanImei, ln.OldImei, StringComparison.OrdinalIgnoreCase))
                    {
                        if (Scalar(c, "SELECT COUNT(*) FROM stock_units WHERE imei=$imei AND id<>$sid AND deleted_at IS NULL", ("$imei", cleanImei), ("$sid", stockUnitId)) > 0)
                            throw new InvalidOperationException($"IMEI '{cleanImei}' đã tồn tại trên thiết bị khác.");
                        Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE imei=$imei AND id<>$sid AND deleted_at IS NOT NULL", ("$imei", cleanImei), ("$sid", stockUnitId));
                        Run(c, "UPDATE stock_units SET imei=$imei, updated_at=CURRENT_TIMESTAMP WHERE id=$sid", ("$imei", cleanImei), ("$sid", stockUnitId));
                    }
                    Run(c, "UPDATE v7_order_lines SET imei=$imei, plate_no=$plate, vin_no=$vin, stock_unit_id=$sid WHERE id=$lid",
                        ("$imei", cleanImei), ("$plate", cleanPlate), ("$vin", cleanVin), ("$sid", stockUnitId), ("$lid", ln.LineId));
                    Run(c, "UPDATE activations SET plate_no=$plate, vin_no=$vin, activated_at=$act, expires_at=$exp, updated_at=datetime('now'), updated_by=$actor WHERE id=$aid",
                        ("$plate", cleanPlate), ("$vin", cleanVin), ("$act", actDateStr), ("$exp", nextActExp), ("$actor", actor > 0 ? actor : null), ("$aid", existingActId));

                    if (!IsMainDeveloper(c, actor) && (!string.Equals(oldActExp, nextActExp, StringComparison.OrdinalIgnoreCase) || !string.Equals(ln.OldPlate, cleanPlate, StringComparison.Ordinal) || !string.Equals(ln.OldImei, cleanImei, StringComparison.OrdinalIgnoreCase)))
                    {
                        var actorLbl = Str(c, "SELECT CASE WHEN COALESCE(TRIM(display_name),'')<>'' THEN TRIM(display_name) || ' (' || username || ')' ELSE username END FROM app_users WHERE id=$u", ("$u", actor));
                        Run(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,'UPDATE_ACTIVATION','ACTIVATION',$aid,$d)",
                            ("$actor", actor > 0 ? actor : null), ("$aid", existingActId),
                            ("$d", $"[{actorLbl}] Cập nhật từ Đơn {orderCode} · IMEI {cleanImei} ({cleanPlate}): Kích hoạt {actDateStr} · Ngày hết hạn {(string.IsNullOrWhiteSpace(oldActExp) ? "—" : oldActExp)} → {nextActExp}"));
                    }
                }
                else
                {
                    // Dòng này hoàn thành trước khi có IMEI -> Nay CSKH / Kế toán bổ sung BSX + IMEI và kích hoạt thuê bao (khớp kho 100%, không trừ 2 lần!)
                    ValidateImeiNotActiveOrPendingOnOtherOrder(c, cleanImei, id);
                    var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
                    var actorParam = actor > 0 ? (object)actor : DBNull.Value;
                    var defaultWh = warehouse > 0 ? warehouse : Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");

                    if (stockUnitId > 0)
                    {
                        // Tồn kho ĐÃ được trừ vào bản ghi stockUnitId khi bấm Hoàn thành đơn trước đó
                        var otherId = Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE UPPER(TRIM(imei))=UPPER($imei) AND id<>$sid AND deleted_at IS NULL LIMIT 1), 0)",
                            ("$imei", cleanImei), ("$sid", stockUnitId));
                        if (otherId > 0)
                        {
                            ReclaimAnonymouslyHeldStockUnitIfNeeded(c, otherId, warehouse, actor);
                            var otherStatus = Str(c, "SELECT status FROM stock_units WHERE id=$id", ("$id", otherId));
                            var otherProdId = Scalar(c, "SELECT COALESCE((SELECT product_id FROM stock_units WHERE id=$oid), $p)", ("$oid", otherId), ("$p", ln.ProductId));

                            if (otherStatus is "IN_STOCK" or "CONSIGNED" or "TECHNICIAN")
                            {
                                if (Scalar(c, "SELECT COUNT(*) FROM v7_stock_effects WHERE stock_unit_id=$oid AND order_id<>$o", ("$oid", otherId), ("$o", id)) > 0)
                                    DetachStockEffectToArchive(c, otherId, actor);

                                ReleaseOrSwapExistingSlotIntoTargetUnit(c, stockUnitId, otherId, otherProdId, otherStatus, id, customer, defaultWh, cleanImei, cleanPlate, cleanVin);
                                stockUnitId = otherId;
                            }
                            else
                            {
                                // otherId đang ở trạng thái INSTALLED nhưng chưa kích hoạt (đang nằm trong 1 đơn xuất lô CHỜ-NHẬP-IMEI khác khi IN_STOCK = 0):
                                // Hoán đổi trực tiếp 2 slot giữ chỗ tạm cho nhau để cả 2 đơn vẫn giữ nguyên số lượng đã trừ kho mà không chặn CSKH!
                                using (AuditRuntime.AllowCompletedOrderSync())
                                {
                                    Run(c, "UPDATE v7_order_lines SET stock_unit_id=$sid WHERE stock_unit_id=$oid AND order_id<>$o AND (imei IS NULL OR TRIM(imei)='')",
                                        ("$sid", stockUnitId), ("$oid", otherId), ("$o", id));
                                }
                                Run(c, "UPDATE stock_units SET customer_id=$c, updated_at=CURRENT_TIMESTAMP WHERE id=$oid",
                                    ("$c", customer), ("$oid", otherId));
                                if (Scalar(c, "SELECT COUNT(*) FROM v7_stock_effects WHERE stock_unit_id=$oid AND order_id<>$o", ("$oid", otherId), ("$o", id)) > 0)
                                    DetachStockEffectToArchive(c, otherId, actor);
                                DetachStockEffectToArchive(c, stockUnitId, actor);
                                UpsertStockEffect(c, id, otherId);
                                stockUnitId = otherId;
                            }
                        }
                        else
                        {
                            var heldImei = Str(c, "SELECT COALESCE(imei,'') FROM stock_units WHERE id=$sid", ("$sid", stockUnitId));
                            var heldProdId = Scalar(c, "SELECT COALESCE((SELECT product_id FROM stock_units WHERE id=$sid), $p)", ("$sid", stockUnitId), ("$p", ln.ProductId));
                            if (!heldImei.StartsWith("KHO-", StringComparison.OrdinalIgnoreCase) && !string.Equals(heldImei, cleanImei, StringComparison.OrdinalIgnoreCase))
                            {
                                var khoSlotId = Scalar(c, @"SELECT COALESCE((SELECT id FROM stock_units
                                    WHERE product_id=$p AND imei LIKE 'KHO-%' AND status='IN_STOCK' AND deleted_at IS NULL
                                    ORDER BY CASE WHEN warehouse_id=$w THEN 0 ELSE 1 END, id DESC LIMIT 1), 0)",
                                    ("$p", heldProdId), ("$w", warehouse));
                                if (khoSlotId > 0)
                                {
                                    if (Scalar(c, "SELECT COUNT(*) FROM v7_stock_effects WHERE stock_unit_id=$kid AND order_id<>$o", ("$kid", khoSlotId), ("$o", id)) > 0)
                                        DetachStockEffectToArchive(c, khoSlotId, actor);
                                    Run(c, "UPDATE stock_units SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                                        ("$w", defaultWh), ("$sid", stockUnitId));
                                    Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE UPPER(TRIM(imei))=UPPER($imei) AND id<>$kid AND deleted_at IS NOT NULL",
                                        ("$imei", cleanImei), ("$kid", khoSlotId));
                                    Run(c, "UPDATE stock_units SET imei=$imei, status='INSTALLED', warehouse_id=NULL, customer_id=$c, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$kid",
                                        ("$imei", cleanImei), ("$c", customer), ("$kid", khoSlotId));
                                    Run(c, "UPDATE inventory_transaction_lines SET stock_unit_id=$kid, product_id=$kp WHERE stock_unit_id=$sid AND deleted_at IS NULL",
                                        ("$kid", khoSlotId), ("$kp", heldProdId), ("$sid", stockUnitId));
                                    Run(c, "UPDATE v7_stock_effects SET stock_unit_id=$kid WHERE order_id=$o AND stock_unit_id=$sid",
                                        ("$kid", khoSlotId), ("$o", id), ("$sid", stockUnitId));
                                    stockUnitId = khoSlotId;
                                }
                                else
                                {
                                    // Chốt bảo vệ ERP #2 (Chống gõ nhầm số IMEI khi bổ sung trên đơn đã trừ tồn kho):
                                    throw new InvalidOperationException(
                                        $"Mã IMEI '{cleanImei}' không tồn tại trong Kho nội bộ / Ký gửi / Kỹ thuật. " +
                                        $"Vui lòng kiểm tra lại xem có gõ nhầm số IMEI không, hoặc nhờ Kế toán nhập lô IMEI vào Kho trước (nếu đơn này dùng thiết bị ngoài kho thì bấm chuyển đơn sang 'Không trừ tồn kho' trước khi lưu).");
                                }
                            }
                            else
                            {
                                Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE UPPER(TRIM(imei))=UPPER($imei) AND id<>$sid AND deleted_at IS NOT NULL",
                                    ("$imei", cleanImei), ("$sid", stockUnitId));
                                Run(c, "UPDATE stock_units SET imei=$imei, status='INSTALLED', warehouse_id=NULL, customer_id=$c, updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                                    ("$imei", cleanImei), ("$c", customer), ("$sid", stockUnitId));
                            }
                        }
                    }
                    else
                    {
                        // Đơn chưa giữ stock_unit_id (VD: đơn Không trừ tồn kho hoặc đơn lẻ đi lắp bổ sung IMEI sau)
                        var matchId = Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE UPPER(TRIM(imei))=UPPER($imei) AND deleted_at IS NULL LIMIT 1), 0)", ("$imei", cleanImei));
                        if (matchId > 0)
                        {
                            ReclaimAnonymouslyHeldStockUnitIfNeeded(c, matchId, warehouse, actor);
                            var matchStatus = Str(c, "SELECT status FROM stock_units WHERE id=$id", ("$id", matchId));
                            var matchProdId = Scalar(c, "SELECT COALESCE((SELECT product_id FROM stock_units WHERE id=$id), $p)", ("$id", matchId), ("$p", ln.ProductId));
                            var matchWh = Scalar(c, "SELECT COALESCE(warehouse_id, $w) FROM stock_units WHERE id=$id", ("$w", defaultWh), ("$id", matchId));

                            if (matchStatus is "IN_STOCK" or "CONSIGNED" or "TECHNICIAN")
                            {
                                var matchKgId = Scalar(c, "SELECT COALESCE(consigned_order_id, 0) FROM stock_units WHERE id=$sid", ("$sid", matchId));
                                // Thiết bị có sẵn trong Kho của Kế toán -> xuất kho & gắn bút toán SALE_OUT chuẩn xác
                                var txCode = "XK-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
                                Run(c, "INSERT INTO inventory_transactions(code,movement_type,warehouse_id,customer_id,actor_user_id,notes) VALUES($code,'SALE_OUT',$w,$c,$actor,$note)",
                                    ("$code", txCode), ("$w", matchWh > 0 ? matchWh : defaultWh), ("$c", customer), ("$actor", actor), ("$note", $"Xuất lắp đặt bổ sung IMEI đơn {orderCode}"));
                                var newOutTxId = Scalar(c, "SELECT last_insert_rowid()");
                                var unitCost = QuoteOrderPrice(c, customer, matchProdId, includeInstallPrice: true, durationMonths: durationMonths).Cost;
                                Run(c, "INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd) VALUES($t,$s,$p,$cost)",
                                    ("$t", newOutTxId), ("$s", matchId), ("$p", matchProdId), ("$cost", unitCost));
                                Run(c, "UPDATE stock_units SET status='INSTALLED', warehouse_id=NULL, customer_id=$c, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                                    ("$c", customer), ("$sid", matchId));
                                if (matchKgId > 0)
                                    MarkConsignmentUnitInstalled(c, matchKgId, matchId, id, cleanImei, cleanPlate, cleanVin);
                                UpsertStockEffect(c, id, matchId);
                                deductStock = true;
                            }
                            else
                            {
                                // Chốt bảo vệ ERP #1 (Chống tính trùng công nợ 2 đơn):
                                var holder = GetHoldingAnonymousCompletedOrder(c, matchId, id);
                                if (holder.OrderId > 0 && holder.BilledAmountVnd > 0)
                                {
                                    throw new InvalidOperationException(
                                        $"Mã IMEI '{cleanImei}' đã xuất bán và ghi nhận công nợ ({holder.BilledAmountVnd:N0} ₫) trong đơn lô {holder.OrderCode}. " +
                                        $"Vui lòng mở trực tiếp đơn {holder.OrderCode} để điền Biển số xe + IMEI cho dòng chờ nhập (tránh tính trùng công nợ 2 lần cho cùng 1 thiết bị).");
                                }

                                // matchId đang ở slot CHỜ-NHẬP-IMEI của đơn giữ chỗ 0 ₫ -> tiếp nhận luôn mà không trừ kho lần 2
                                using (AuditRuntime.AllowCompletedOrderSync())
                                {
                                    Run(c, "UPDATE v7_order_lines SET stock_unit_id=NULL WHERE stock_unit_id=$sid AND order_id<>$o AND (imei IS NULL OR TRIM(imei)='')",
                                        ("$sid", matchId), ("$o", id));
                                }
                                Run(c, "UPDATE stock_units SET status='INSTALLED', warehouse_id=NULL, customer_id=$c, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                                    ("$c", customer), ("$sid", matchId));
                                if (Scalar(c, "SELECT COUNT(*) FROM v7_stock_effects WHERE stock_unit_id=$sid AND order_id<>$o", ("$sid", matchId), ("$o", id)) > 0)
                                    DetachStockEffectToArchive(c, matchId, actor);
                                UpsertStockEffect(c, id, matchId);
                            }
                            stockUnitId = matchId;
                        }
                        else if (deductStock)
                        {
                            var khoSlotId = Scalar(c, @"SELECT COALESCE((SELECT id FROM stock_units
                                WHERE product_id=$p AND imei LIKE 'KHO-%' AND status='IN_STOCK' AND deleted_at IS NULL
                                ORDER BY CASE WHEN warehouse_id=$w THEN 0 ELSE 1 END, id DESC LIMIT 1), 0)",
                                ("$p", ln.ProductId), ("$w", warehouse));
                            if (khoSlotId > 0)
                            {
                                var txCode = "XK-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
                                Run(c, "INSERT INTO inventory_transactions(code,movement_type,warehouse_id,customer_id,actor_user_id,notes) VALUES($code,'SALE_OUT',$w,$c,$actor,$note)",
                                    ("$code", txCode), ("$w", defaultWh), ("$c", customer), ("$actor", actor), ("$note", $"Xuất lắp đặt bổ sung IMEI đơn {orderCode}"));
                                var newOutTxId = Scalar(c, "SELECT last_insert_rowid()");
                                var unitCost = QuoteOrderPrice(c, customer, ln.ProductId, includeInstallPrice: true, durationMonths: durationMonths).Cost;
                                Run(c, "INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd) VALUES($t,$s,$p,$cost)",
                                    ("$t", newOutTxId), ("$s", khoSlotId), ("$p", ln.ProductId), ("$cost", unitCost));
                                Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE UPPER(TRIM(imei))=UPPER($imei) AND id<>$kid AND deleted_at IS NOT NULL",
                                    ("$imei", cleanImei), ("$kid", khoSlotId));
                                Run(c, "UPDATE stock_units SET imei=$imei, status='INSTALLED', warehouse_id=NULL, customer_id=$c, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$kid",
                                    ("$imei", cleanImei), ("$c", customer), ("$kid", khoSlotId));
                                UpsertStockEffect(c, id, khoSlotId);
                                stockUnitId = khoSlotId;
                            }
                            else
                            {
                                throw new InvalidOperationException(
                                    $"Mã IMEI '{cleanImei}' không tồn tại trong Kho nội bộ / Ký gửi / Kỹ thuật. " +
                                    $"Vui lòng kiểm tra lại xem có gõ nhầm số IMEI không, hoặc nhờ Kế toán nhập lô IMEI vào Kho trước (nếu đơn này dùng thiết bị ngoài kho thì bấm chuyển đơn sang 'Không trừ tồn kho' trước khi lưu).");
                            }
                        }
                        else
                        {
                            Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE UPPER(TRIM(imei))=UPPER($imei) AND deleted_at IS NOT NULL", ("$imei", cleanImei));
                            Run(c, "INSERT INTO stock_units(product_id,imei,status,customer_id) VALUES($p,$imei,'INSTALLED',$c)",
                                ("$p", ln.ProductId), ("$imei", cleanImei), ("$c", customer));
                            stockUnitId = Scalar(c, "SELECT last_insert_rowid()");
                        }
                    }

                    var actProdId = Scalar(c, "SELECT COALESCE((SELECT product_id FROM stock_units WHERE id=$sid), $p)", ("$sid", stockUnitId), ("$p", ln.ProductId));
                    var recvCost = Scalar(c, @"SELECT COALESCE((SELECT l.unit_cost_snapshot_vnd FROM inventory_transaction_lines l
                        JOIN inventory_transactions tx ON tx.id=l.transaction_id
                        WHERE l.stock_unit_id=$sid AND l.deleted_at IS NULL AND tx.deleted_at IS NULL AND tx.movement_type='RECEIVE'
                        ORDER BY l.id DESC LIMIT 1), 0)", ("$sid", stockUnitId));
                    var effLineCost = recvCost > 0 ? recvCost : QuoteOrderPrice(c, customer, actProdId, includeInstallPrice: true, durationMonths: durationMonths).Cost;
                    Run(c, @"INSERT INTO activations(v7_order_id,stock_unit_id,customer_id,product_id,plate_no,vin_no,activated_at,expires_at)
                        VALUES($o,$s,$c,$p,$plate,$vin,$act,$exp)",
                        ("$o", id), ("$s", stockUnitId), ("$c", customer), ("$p", actProdId), ("$plate", cleanPlate), ("$vin", cleanVin), ("$act", actDateStr), ("$exp", expDateStr));
                    var createdActId = Scalar(c, "SELECT last_insert_rowid()");
                    using (AuditRuntime.AllowCompletedOrderSync())
                    {
                        Run(c, "UPDATE v7_order_lines SET product_id=$ap, unit_cost_snapshot_vnd=CASE WHEN unit_cost_snapshot_vnd>0 THEN unit_cost_snapshot_vnd ELSE $uc END, imei=$imei, plate_no=$plate, vin_no=$vin, stock_unit_id=$sid, activation_id=$aid WHERE id=$lid",
                            ("$ap", actProdId), ("$uc", effLineCost), ("$imei", cleanImei), ("$plate", cleanPlate), ("$vin", cleanVin), ("$sid", stockUnitId), ("$aid", createdActId), ("$lid", ln.LineId));
                    }
                    activatedCount++;
                }

                allImeis.Add(cleanImei);
                if (!string.IsNullOrWhiteSpace(cleanPlate)) allPlates.Add(cleanPlate);
                if (!string.IsNullOrWhiteSpace(cleanVin)) allVins.Add(cleanVin);
            }

            var effNewNotes = notes is not null && (!isAccLocked || IsMainDeveloper(c, actor))
                ? notes.Trim()
                : oldOrderNotes;
            var notesChanged = !string.Equals(oldOrderNotes, effNewNotes, StringComparison.Ordinal);

            using (AuditRuntime.AllowCompletedOrderSync())
            {
                var updatedCost = Scalar(c, "SELECT COALESCE(SUM(quantity * unit_cost_snapshot_vnd), 0) FROM v7_order_lines WHERE order_id=$id AND deleted_at IS NULL", ("$id", id));
                Run(c, "UPDATE v7_orders SET deduct_stock=$ded, unit_cost_snapshot_vnd=$uc, imei=$imei, plate_no=$plate, vin_no=$vin, activated_at=$act, notes=$notes WHERE id=$id",
                    ("$ded", deductStock ? 1 : 0),
                    ("$uc", updatedCost),
                    ("$imei", allImeis.Count > 0 ? string.Join(", ", allImeis) : "CHỜ-NHẬP-IMEI"),
                    ("$plate", string.Join(", ", allPlates.Distinct())),
                    ("$vin", string.Join(", ", allVins.Distinct())),
                    ("$act", actDateStr),
                    ("$notes", effNewNotes),
                    ("$id", id));
                SyncSupplementedChildOrderToParentConsignment(c, id);
            }

            // Đồng bộ ngay thông tin IMEI + Biển số + Ghi chú sang Hóa đơn công nợ SALE (nếu chứng từ chưa chốt số khóa sổ)
            var unlockedSaleInvId = Scalar(c, "SELECT COALESCE((SELECT id FROM invoices WHERE v7_order_id=$o AND invoice_type='SALE' AND deleted_at IS NULL AND status<>'VOID' AND COALESCE(is_locked,0)=0 ORDER BY id DESC LIMIT 1), 0)", ("$o", id));
            if (unlockedSaleInvId > 0)
            {
                var ordNoInst = Scalar(c, "SELECT COALESCE(no_install_fee, 0) FROM v7_orders WHERE id=$id", ("$id", id)) == 1;
                var ordContact = Str(c, "SELECT COALESCE(contact_name, '') FROM v7_orders WHERE id=$id", ("$id", id));
                var ordAddr = Str(c, "SELECT COALESCE(install_address, '') FROM v7_orders WHERE id=$id", ("$id", id));
                var ordSrc = Str(c, "SELECT COALESCE(sale_source, '') FROM v7_orders WHERE id=$id", ("$id", id));

                var syncedLines = new List<(long ProdId, string ProdName, bool IsSer, long Qty, long Price, string Im, string Pl)>();
                using (var slq = Cmd(c, @"SELECT l.product_id, p.name, p.is_serialized, l.quantity, l.unit_price_vnd, COALESCE(l.imei,''), COALESCE(l.plate_no,'')
                    FROM v7_order_lines l JOIN products p ON p.id=l.product_id
                    WHERE l.order_id=$o AND l.deleted_at IS NULL ORDER BY l.id", ("$o", id)))
                using (var slr = slq.ExecuteReader())
                {
                    while (slr.Read())
                        syncedLines.Add((slr.GetInt64(0), slr.GetString(1), slr.GetInt64(2) == 1, slr.GetInt64(3), slr.GetInt64(4), slr.GetString(5), slr.GetString(6)));
                }

                var baseInvNote = ordNoInst ? $"Đơn hàng {orderCode} (Không tính công lắp — Giá chưa lắp)" : $"Đơn hàng lắp đặt {orderCode}";
                var invSegs = new List<string> { baseInvNote };
                var serLines = syncedLines.Where(x => x.IsSer).ToList();
                if (serLines.Count > 0)
                {
                    var vehSum = string.Join("; ", serLines.Select(v =>
                    {
                        var im = v.Im.Trim();
                        var pl = v.Pl.Trim();
                        if (!string.IsNullOrWhiteSpace(im) && !string.IsNullOrWhiteSpace(pl)) return $"IMEI: {im} · Biển số: {pl}";
                        if (!string.IsNullOrWhiteSpace(im)) return $"IMEI: {im}";
                        if (!string.IsNullOrWhiteSpace(pl)) return $"Chưa nhập IMEI · Biển số: {pl}";
                        return "Chưa nhập IMEI";
                    }));
                    invSegs.Add($"Thiết bị: {vehSum} (Hạn: {actDateStr} → {expDateStr})");
                }
                if (!string.IsNullOrWhiteSpace(ordContact)) invSegs.Add($"Chủ xe/KH: {ordContact.Trim()}");
                if (!string.IsNullOrWhiteSpace(ordAddr)) invSegs.Add($"Đ/c: {ordAddr.Trim()}");
                if (!string.IsNullOrWhiteSpace(ordSrc)) invSegs.Add($"NV bán hàng: {ordSrc.Trim()}");
                if (!string.IsNullOrWhiteSpace(effNewNotes)) invSegs.Add($"Ghi chú: {effNewNotes.Trim()}");
                var newInvNotes = string.Join(" · ", invSegs);

                Run(c, "UPDATE invoices SET notes=$notes WHERE id=$i", ("$notes", newInvNotes), ("$i", unlockedSaleInvId));
                var nowIsoInv = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
                var actorInvParam = actor > 0 ? (object)actor : DBNull.Value;
                Run(c, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                    ("$now", nowIsoInv), ("$actor", actorInvParam), ("$i", unlockedSaleInvId));

                var descPrefix = ordNoInst ? "Thiết bị (Không tính công lắp)" : "Thiết bị & lắp đặt";
                foreach (var grp in syncedLines.GroupBy(x => (x.ProdId, x.ProdName, x.Price)))
                {
                    var grpVeh = grp.Where(x => x.IsSer).Select(v =>
                    {
                        var im = v.Im.Trim();
                        var pl = v.Pl.Trim();
                        if (!string.IsNullOrWhiteSpace(im) && !string.IsNullOrWhiteSpace(pl)) return $"IMEI: {im} · BS: {pl}";
                        if (!string.IsNullOrWhiteSpace(im)) return $"IMEI: {im}";
                        if (!string.IsNullOrWhiteSpace(pl)) return $"Chưa nhập IMEI · BS: {pl}";
                        return "";
                    }).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
                    var lineDesc = grpVeh.Count > 0
                        ? $"{descPrefix}: {grp.Key.ProdName} — {string.Join("; ", grpVeh)}"
                        : $"{descPrefix}: {grp.Key.ProdName}";
                    Run(c, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$desc,$p,$q,$price)",
                        ("$i", unlockedSaleInvId), ("$desc", lineDesc), ("$p", grp.Key.ProdId), ("$q", grp.Sum(x => x.Qty)), ("$price", grp.Key.Price));
                }
            }

            // Đồng bộ chứng từ Công nợ Phải trả NCC (LNCC-...) nếu là đơn Hãng đi lắp không trừ kho (hoặc hủy LNCC- nếu IMEI bổ sung vừa tự động khớp trừ kho nội bộ)
            GroupPriceResolver.SyncPartnerOrderSupplierInvoices(c, null, id, actor, IsMainDeveloper(c, actor));

            Event(c, id, actor, "SUPPLEMENTED_IMEI");
            if (!IsMainDeveloper(c, actor))
            {
                var actorLbl = Str(c, "SELECT CASE WHEN COALESCE(TRIM(display_name),'')<>'' THEN TRIM(display_name) || ' (' || username || ')' ELSE username END FROM app_users WHERE id=$u", ("$u", actor));
                var noteDiffSeg = notesChanged
                    ? $" · Ghi chú: {(string.IsNullOrWhiteSpace(oldOrderNotes) ? "—" : oldOrderNotes)} → {(string.IsNullOrWhiteSpace(effNewNotes) ? "—" : effNewNotes)}"
                    : "";
                Run(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,'UPDATE_COMPLETED_ORDER_IMEI','V7_ORDER',$id,$d)",
                    ("$actor", actor > 0 ? actor : null), ("$id", id),
                    ("$d", $"[{actorLbl}] Cập nhật IMEI / Biển số / Thời hạn / Ghi chú đơn {orderCode}: Kích hoạt {actDateStr} → Hết hạn {expDateStr} · IMEI: {(allImeis.Count > 0 ? string.Join(", ", allImeis) : "CHỜ-NHẬP-IMEI")}{noteDiffSeg}"));
            }
            return activatedCount;
        });
        DemoDb.NotifyDevicesChanged();
        return newlyActivated;
    }

    public void Cancel(long actor, long id)
    {
        var notifyDevices = false;
        Tx(actor, c => {
            var curSt = Status(c, id);
            var isMainDev = IsMainDeveloper(c, actor);

            using var oq = Cmd(c, "SELECT COALESCE(warehouse_id, 0), source, COALESCE(deduct_stock, 1), COALESCE(order_kind, 'INSTALL'), COALESCE(notes, '') FROM v7_orders WHERE id=$id", ("$id", id));
            long orderWh = 0;
            string source = "INTERNAL";
            bool deductStock = true;
            string orderKind = "INSTALL";
            string curNotes = "";
            using (var or = oq.ExecuteReader())
            {
                if (!or.Read()) throw new InvalidOperationException("Không tìm thấy đơn hàng.");
                orderWh = or.GetInt64(0);
                source = or.GetString(1);
                deductStock = or.GetInt64(2) == 1;
                orderKind = or.GetString(3);
                curNotes = or.GetString(4);
            }
            var defaultWh = orderWh > 0 ? orderWh : Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");

            if (!isMainDev)
            {
                if (curSt == "COMPLETED")
                    throw new UnauthorizedAccessException("Đơn hàng đã hoàn thành và khóa cố định, không thể hủy.");

                Role(c, actor, "ADMIN", "MANAGER", "CSKH", "WAREHOUSE", "ACCOUNTANT", "SELLER");

                if (string.Equals(orderKind, "CONSIGNMENT", StringComparison.OrdinalIgnoreCase))
                {
                    var installedCnt = Scalar(c, "SELECT COUNT(*) FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL AND consignment_line_status='INSTALLED'", ("$o", id));
                    if (installedCnt > 0)
                        throw new InvalidOperationException("Đơn ký gửi này đã có thiết bị được lắp đặt nghiệm thu. Vui lòng dùng nút '↩ Thu hồi về kho' cho các thiết bị còn đang giữ.");

                    using var qRet = Cmd(c, @"SELECT product_id, warehouse_id, location_id,
                        ABS(SUM(CASE WHEN ref_type='V7_CONSIGN_OUT' THEN delta_qty ELSE 0 END))
                        - COALESCE((SELECT SUM(q2.delta_qty) FROM quantity_movements q2 WHERE q2.ref_type='V7_CONSIGN_RETURN' AND q2.ref_id=$o AND q2.product_id=quantity_movements.product_id AND q2.deleted_at IS NULL), 0) AS rem
                        FROM quantity_movements
                        WHERE ref_type='V7_CONSIGN_OUT' AND ref_id=$o AND delta_qty < 0 AND deleted_at IS NULL
                        GROUP BY product_id, warehouse_id, location_id", ("$o", id));
                    var qtyToReturn = new List<(long ProdId, long WhId, long LocId, long RemQty)>();
                    using (var qr = qRet.ExecuteReader())
                    {
                        while (qr.Read())
                        {
                            var rem = qr.GetInt64(3);
                            if (rem > 0) qtyToReturn.Add((qr.GetInt64(0), qr.GetInt64(1), qr.GetInt64(2), rem));
                        }
                    }
                    foreach (var qItem in qtyToReturn)
                    {
                        Run(c, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,ref_type,ref_id,note,actor_user_id)
                            VALUES('QTH-'||lower(hex(randomblob(8))),$p,$w,$l,$d,'RECEIVE','V7_CONSIGN_RETURN',$o,'Hoàn trả hàng ký gửi khi hủy đơn',$u)",
                            ("$p", qItem.ProdId), ("$w", qItem.WhId), ("$l", qItem.LocId), ("$d", qItem.RemQty), ("$o", id), ("$u", actor));
                    }
                }

                // Hoàn trả toàn bộ IMEI / stock_unit_id trên đơn chưa hoàn thành về lại Kho (IN_STOCK) & xóa liên kết IMEI khỏi đơn hủy
                var releasedImeis = new List<string>();
                var cancelLines = new List<(long Sid, string Imei)>();
                using (var clq = Cmd(c, "SELECT COALESCE(stock_unit_id, 0), COALESCE(imei, '') FROM v7_order_lines WHERE order_id=$o", ("$o", id)))
                using (var clr = clq.ExecuteReader())
                {
                    while (clr.Read())
                        cancelLines.Add((clr.GetInt64(0), clr.GetString(1).Trim()));
                }

                var cancelOrderProtected = new HashSet<string>(
                    cancelLines.Select(x => x.Imei).Where(s => !string.IsNullOrWhiteSpace(s) && s != "CHỜ-NHẬP-IMEI"),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var (sid, imei) in cancelLines)
                {
                    if (!string.IsNullOrWhiteSpace(imei) && imei != "CHỜ-NHẬP-IMEI")
                        releasedImeis.Add(imei);

                    var resolvedSid = sid > 0
                        ? sid
                        : (!string.IsNullOrWhiteSpace(imei)
                            ? Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE UPPER(TRIM(imei))=UPPER($i) AND deleted_at IS NULL LIMIT 1), 0)", ("$i", imei))
                            : 0);
                    if (resolvedSid > 0)
                    {
                        ReclaimAnonymouslyHeldStockUnitIfNeeded(c, resolvedSid, defaultWh, actor, cancelOrderProtected);
                        var activeOnOther = Scalar(c, @"SELECT COUNT(*) FROM activations a
                            WHERE a.stock_unit_id=$s AND a.deleted_at IS NULL AND COALESCE(a.is_pre_declared,0)=0", ("$s", resolvedSid)) > 0;
                        var heldByOtherCompleted = Scalar(c, @"SELECT COUNT(*) FROM v7_order_lines l2 JOIN v7_orders o2 ON o2.id=l2.order_id
                            WHERE l2.stock_unit_id=$s AND o2.id<>$o AND o2.status='COMPLETED' AND o2.deleted_at IS NULL AND l2.deleted_at IS NULL",
                            ("$s", resolvedSid), ("$o", id)) > 0;
                        if (!activeOnOther && !heldByOtherCompleted)
                        {
                            var unitStatus = Str(c, "SELECT COALESCE((SELECT status FROM stock_units WHERE id=$s), '')", ("$s", resolvedSid));
                            if (unitStatus is "CONSIGNED" or "TECHNICIAN" or "INSTALLED")
                            {
                                DetachStockEffectToArchive(c, resolvedSid, actor);
                                Run(c, "UPDATE stock_units SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, consigned_order_id=NULL, consigned_holder_type='', consigned_supplier_id=NULL, consigned_holder_name='', updated_at=CURRENT_TIMESTAMP WHERE id=$s",
                                    ("$w", defaultWh), ("$s", resolvedSid));
                            }
                        }
                    }
                }

                var nextNotes = curNotes;
                if (releasedImeis.Count > 0 && !nextNotes.Contains("Đã hoàn kho IMEI", StringComparison.OrdinalIgnoreCase))
                {
                    var imeiListStr = string.Join(", ", releasedImeis.Distinct(StringComparer.OrdinalIgnoreCase));
                    nextNotes = string.IsNullOrWhiteSpace(nextNotes)
                        ? $"[Đã hoàn kho IMEI khi hủy: {imeiListStr}]"
                        : $"{nextNotes} · [Đã hoàn kho IMEI khi hủy: {imeiListStr}]";
                }

                Run(c, "UPDATE v7_order_lines SET imei=NULL, stock_unit_id=NULL, activation_id=NULL WHERE order_id=$id", ("$id", id));
                Run(c, "UPDATE v7_orders SET status='CANCELLED', imei=NULL, notes=$n WHERE id=$id", ("$n", nextNotes), ("$id", id));
                if (curSt != "CANCELLED")
                    Event(c, id, actor, "CANCELLED");
                notifyDevices = true;
                return 0;
            }

            // Role Main (ẩn): Hủy & Xóa cứng đơn hàng trên toàn hệ thống (áp dụng cho mọi trạng thái đơn hàng)
            notifyDevices = true;

            // Helper xóa cứng chứng từ kế toán (payment_allocations, payments, invoice_lines, invoices)
            static void HardDeleteInvoice(SqliteConnection conn, long invId)
            {
                var payIds = new List<long>();
                using (var pq = Cmd(conn, "SELECT payment_id FROM payment_allocations WHERE invoice_id=$i", ("$i", invId)))
                using (var pr = pq.ExecuteReader())
                {
                    while (pr.Read()) payIds.Add(pr.GetInt64(0));
                }
                Run(conn, "DELETE FROM payment_allocations WHERE invoice_id=$i", ("$i", invId));
                foreach (var pid in payIds.Distinct())
                {
                    if (Scalar(conn, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p", ("$p", pid)) == 0)
                        Run(conn, "DELETE FROM payments WHERE id=$p", ("$p", pid));
                }
                Run(conn, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", invId));
                Run(conn, "DELETE FROM invoices WHERE id=$i", ("$i", invId));
            }

            if (string.Equals(orderKind, "RENEWAL", StringComparison.OrdinalIgnoreCase))
            {
                // Xóa cứng Đơn gia hạn: chỉ xóa các bản ghi renewals & hóa đơn RENEWAL của đơn này và khôi phục hạn cũ của xe (KHÔNG xóa xe / thiết bị gốc!)
                var renItems = new List<(long RenId, long ActId, string PrevExp)>();
                using (var rq = Cmd(c, "SELECT id, activation_id, previous_expiry FROM renewals WHERE v7_order_id=$o", ("$o", id)))
                using (var rr = rq.ExecuteReader())
                {
                    while (rr.Read()) renItems.Add((rr.GetInt64(0), rr.GetInt64(1), rr.GetString(2)));
                }
                Run(c, "UPDATE v7_order_lines SET renewal_id=NULL, activation_id=NULL, stock_unit_id=NULL WHERE order_id=$o", ("$o", id));
                var renOrderInvs = new List<long>();
                using (var iq = Cmd(c, "SELECT id FROM invoices WHERE v7_order_id=$o", ("$o", id)))
                using (var ir = iq.ExecuteReader())
                {
                    while (ir.Read()) renOrderInvs.Add(ir.GetInt64(0));
                }
                foreach (var invId in renOrderInvs) HardDeleteInvoice(c, invId);
                foreach (var ri in renItems)
                {
                    var linkedInvs = new List<long>();
                    using (var riq = Cmd(c, "SELECT id FROM invoices WHERE renewal_id=$r", ("$r", ri.RenId)))
                    using (var rir = riq.ExecuteReader())
                    {
                        while (rir.Read()) linkedInvs.Add(rir.GetInt64(0));
                    }
                    foreach (var invId in linkedInvs) HardDeleteInvoice(c, invId);
                    Run(c, "DELETE FROM renewals WHERE id=$r", ("$r", ri.RenId));

                    var remExp = Str(c, "SELECT COALESCE((SELECT new_expiry FROM renewals WHERE activation_id=$a AND deleted_at IS NULL ORDER BY renewed_at DESC, id DESC LIMIT 1), '')", ("$a", ri.ActId));
                    var reverted = !string.IsNullOrWhiteSpace(remExp) ? remExp : ri.PrevExp;
                    var remCnt = Scalar(c, "SELECT COUNT(*) FROM renewals WHERE activation_id=$a AND deleted_at IS NULL", ("$a", ri.ActId));
                    var remLastAt = Str(c, "SELECT COALESCE((SELECT MAX(renewed_at) FROM renewals WHERE activation_id=$a AND deleted_at IS NULL), '')", ("$a", ri.ActId));
                    Run(c, "UPDATE activations SET expires_at=$exp, renewal_count=$cnt, last_renewed_at=$lat WHERE id=$a",
                        ("$exp", reverted), ("$cnt", remCnt), ("$lat", remLastAt), ("$a", ri.ActId));
                }
                Run(c, "UPDATE v7_orders SET status='CANCELLED' WHERE id=$o AND status='COMPLETED'", ("$o", id));
                Run(c, "DELETE FROM v7_order_events WHERE order_id=$o", ("$o", id));
                Run(c, "DELETE FROM v7_order_lines WHERE order_id=$o", ("$o", id));
                Run(c, "DELETE FROM v7_orders WHERE id=$o", ("$o", id));
                return 0;
            }

            // 1. Thu thập toàn bộ stock_unit_id và activation_id gắn trực tiếp với đơn hàng này
            var stockUnitIds = new HashSet<long>();
            var activationIds = new HashSet<long>();

            using (var aq = Cmd(c, "SELECT id, stock_unit_id FROM activations WHERE v7_order_id=$o", ("$o", id)))
            using (var ar = aq.ExecuteReader())
            {
                while (ar.Read())
                {
                    activationIds.Add(ar.GetInt64(0));
                    if (!ar.IsDBNull(1) && ar.GetInt64(1) > 0) stockUnitIds.Add(ar.GetInt64(1));
                }
            }

            using (var eq = Cmd(c, "SELECT stock_unit_id FROM v7_stock_effects WHERE order_id=$o", ("$o", id)))
            using (var er = eq.ExecuteReader())
            {
                while (er.Read())
                {
                    if (!er.IsDBNull(0) && er.GetInt64(0) > 0) stockUnitIds.Add(er.GetInt64(0));
                }
            }

            using (var lq = Cmd(c, "SELECT COALESCE(stock_unit_id, 0), COALESCE(imei, '') FROM v7_order_lines WHERE order_id=$o", ("$o", id)))
            using (var lr = lq.ExecuteReader())
            {
                var lineImeis = new List<string>();
                while (lr.Read())
                {
                    var sid = lr.GetInt64(0);
                    var imei = lr.GetString(1).Trim();
                    if (sid > 0) stockUnitIds.Add(sid);
                    else if (!string.IsNullOrWhiteSpace(imei) && imei != "CHỜ-NHẬP-IMEI") lineImeis.Add(imei);
                }
                lr.Close();
                foreach (var imei in lineImeis)
                {
                    var sid = Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE UPPER(TRIM(imei))=UPPER($i) AND deleted_at IS NULL LIMIT 1), 0)", ("$i", imei));
                    if (sid > 0)
                    {
                        // Nếu đơn đang xóa cứng là đơn chưa hoàn thành mà IMEI đang bị đơn 'CHỜ-NHẬP-IMEI' khác mượn tạm slot -> chuyển slot tạm trước để giải phóng sid
                        ReclaimAnonymouslyHeldStockUnitIfNeeded(c, sid, defaultWh, actor);
                        var ownedByOtherOrder = Scalar(c, @"SELECT COUNT(*) FROM v7_order_lines l2 JOIN v7_orders o2 ON o2.id=l2.order_id
                            WHERE l2.stock_unit_id=$s AND o2.id<>$o AND o2.status='COMPLETED' AND o2.deleted_at IS NULL AND l2.deleted_at IS NULL",
                            ("$s", sid), ("$o", id)) > 0
                            || Scalar(c, "SELECT COUNT(*) FROM activations a WHERE a.stock_unit_id=$s AND COALESCE(a.v7_order_id,0)<>$o AND a.deleted_at IS NULL",
                            ("$s", sid), ("$o", id)) > 0;
                        if (!ownedByOtherOrder)
                            stockUnitIds.Add(sid);
                    }
                }
            }

            foreach (var sid in stockUnitIds)
            {
                using var aq2 = Cmd(c, "SELECT id FROM activations WHERE stock_unit_id=$s AND (v7_order_id IS NULL OR v7_order_id=$o)", ("$s", sid), ("$o", id));
                using var ar2 = aq2.ExecuteReader();
                while (ar2.Read()) activationIds.Add(ar2.GetInt64(0));
            }

            // 2. Hoàn tác & xóa cứng lịch sử gia hạn (renewals) + chứng từ RENEWAL + kích hoạt thiết bị (activations)
            Run(c, "UPDATE v7_order_lines SET activation_id=NULL, stock_unit_id=NULL WHERE order_id=$o", ("$o", id));
            foreach (var actId in activationIds)
            {
                var renIds = new List<long>();
                using (var rq = Cmd(c, "SELECT id FROM renewals WHERE activation_id=$a", ("$a", actId)))
                using (var rr = rq.ExecuteReader())
                {
                    while (rr.Read()) renIds.Add(rr.GetInt64(0));
                }
                foreach (var renId in renIds)
                {
                    var renInvIds = new List<long>();
                    using (var riq = Cmd(c, "SELECT id FROM invoices WHERE renewal_id=$r", ("$r", renId)))
                    using (var rir = riq.ExecuteReader())
                    {
                        while (rir.Read()) renInvIds.Add(rir.GetInt64(0));
                    }
                    foreach (var rInvId in renInvIds) HardDeleteInvoice(c, rInvId);
                    Run(c, "DELETE FROM renewals WHERE id=$r", ("$r", renId));
                }
                Run(c, "DELETE FROM activations WHERE id=$a", ("$a", actId));
            }
            Run(c, "DELETE FROM activations WHERE v7_order_id=$o", ("$o", id));

            // 3. Hoàn tác Tồn kho IMEI (stock_units, v7_stock_effects, inventory_transaction_lines, inventory_transactions)
            Run(c, "DELETE FROM v7_stock_effects WHERE order_id=$o", ("$o", id));

            var affectedSaleOutTxIds = new HashSet<long>();
            foreach (var sid in stockUnitIds)
            {
                Run(c, "DELETE FROM v7_stock_effects WHERE stock_unit_id=$s", ("$s", sid));
                long txWh = defaultWh;
                using (var txq = Cmd(c, @"SELECT l.id, tx.id, COALESCE(tx.warehouse_id, 0)
                    FROM inventory_transaction_lines l
                    JOIN inventory_transactions tx ON tx.id = l.transaction_id
                    WHERE l.stock_unit_id=$s AND tx.movement_type='SALE_OUT'
                    ORDER BY l.id DESC", ("$s", sid)))
                using (var txr = txq.ExecuteReader())
                {
                    var lineIdsToDel = new List<long>();
                    while (txr.Read())
                    {
                        lineIdsToDel.Add(txr.GetInt64(0));
                        affectedSaleOutTxIds.Add(txr.GetInt64(1));
                        if (txr.GetInt64(2) > 0) txWh = txr.GetInt64(2);
                    }
                    txr.Close();
                    foreach (var tlId in lineIdsToDel)
                        Run(c, "DELETE FROM inventory_transaction_lines WHERE id=$id", ("$id", tlId));
                }

                var hasSupplierOrReceive = deductStock
                    || Scalar(c, "SELECT CASE WHEN supplier_id IS NOT NULL THEN 1 ELSE 0 END FROM stock_units WHERE id=$s", ("$s", sid)) == 1
                    || Scalar(c, @"SELECT COUNT(*) FROM inventory_transaction_lines l
                        JOIN inventory_transactions tx ON tx.id=l.transaction_id
                        WHERE l.stock_unit_id=$s AND tx.movement_type='RECEIVE'", ("$s", sid)) > 0;

                if (hasSupplierOrReceive)
                {
                    // Hoàn thiết bị về lại trạng thái IN_STOCK tại kho xuất
                    Run(c, @"UPDATE stock_units
                        SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, deleted_at=NULL, updated_at=CURRENT_TIMESTAMP
                        WHERE id=$s",
                        ("$w", txWh > 0 ? txWh : defaultWh), ("$s", sid));
                }
                else if (Scalar(c, "SELECT COUNT(*) FROM warranty_cases WHERE stock_unit_id=$s", ("$s", sid)) == 0 &&
                         Scalar(c, "SELECT COUNT(*) FROM inventory_transaction_lines WHERE stock_unit_id=$s", ("$s", sid)) == 0)
                {
                    Run(c, "DELETE FROM stock_units WHERE id=$s", ("$s", sid));
                }
                else
                {
                    Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id, deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=$s", ("$s", sid));
                }
            }

            foreach (var txId in affectedSaleOutTxIds)
            {
                if (Scalar(c, "SELECT COUNT(*) FROM inventory_transaction_lines WHERE transaction_id=$t", ("$t", txId)) == 0)
                    Run(c, "DELETE FROM inventory_transactions WHERE id=$t AND movement_type='SALE_OUT'", ("$t", txId));
            }

            // 4. Hoàn tác Tồn kho Số lượng (xóa cứng bút toán xuất quantity_movements của đơn hàng này)
            Run(c, "DELETE FROM quantity_movements WHERE ref_type IN ('V7_ORDER','V7_ORDER_CANCEL') AND ref_id=$o", ("$o", id));

            // 5. Hoàn tác & xóa cứng toàn bộ chứng từ kế toán (SALE, SERVICE, phiếu thu/chi) gắn với đơn hàng
            var orderInvIds = new List<long>();
            using (var iq = Cmd(c, "SELECT id FROM invoices WHERE v7_order_id=$o", ("$o", id)))
            using (var ir = iq.ExecuteReader())
            {
                while (ir.Read()) orderInvIds.Add(ir.GetInt64(0));
            }
            foreach (var invId in orderInvIds)
            {
                HardDeleteInvoice(c, invId);
            }

            // 6. XÓA CỨNG (Hard Delete) toàn bộ sự kiện, dòng sản phẩm và đơn hàng khỏi CSDL
            Run(c, "DELETE FROM v7_orders WHERE id=$id AND status='COMPLETED'", ("$id", -1)); // no-op
            Run(c, "UPDATE v7_orders SET status='CANCELLED' WHERE id=$id AND status='COMPLETED'", ("$id", id));
            Run(c, "DELETE FROM v7_order_events WHERE order_id=$id", ("$id", id));
            Run(c, "DELETE FROM v7_order_lines WHERE order_id=$id", ("$id", id));
            Run(c, "DELETE FROM v7_orders WHERE id=$id", ("$id", id));

            // 7. Đồng bộ lại chứng từ Hoa hồng Seller (COMMISSION) đang mở (chưa khóa sổ)
            SyncOpenSellerCommissions(c);

            return 0;
        });

        if (notifyDevices)
        {
            DemoDb.NotifyDevicesChanged();
        }
    }

    /// <summary>
    /// Xóa mềm đơn hàng (dành cho Owner / Admin / Kế toán hoặc Main):
    /// Chuyển đơn sang xóa mềm (deleted_at), hoàn trả toàn bộ thiết bị IMEI & hàng số lượng về lại Kho (IN_STOCK),
    /// xóa mềm thiết bị kích hoạt và hủy chứng từ kế toán chưa khóa sổ để Kho xuất lại cho đơn khác bình thường.
    /// </summary>
    public string SoftDeleteOrder(long actor, long id)
    {
        var msg = Tx(actor, c =>
        {
            if (!IsAdmin(c, actor) && Scalar(c, "SELECT COUNT(*) FROM user_roles ur JOIN roles r ON r.id=ur.role_id WHERE ur.user_id=$u AND ur.deleted_at IS NULL AND r.code='ACCOUNTANT'", ("$u", actor)) == 0)
                throw new UnauthorizedAccessException("Chỉ Quản trị (Admin), Kế toán hoặc Chủ sở hữu (Owner) mới được xóa mềm đơn hàng.");

            using var oq = Cmd(c, "SELECT code, status, COALESCE(warehouse_id, 0), source, COALESCE(deduct_stock, 1), COALESCE(order_kind, 'INSTALL') FROM v7_orders WHERE id=$id AND deleted_at IS NULL", ("$id", id));
            using var or = oq.ExecuteReader();
            if (!or.Read()) throw new InvalidOperationException("Không tìm thấy đơn hàng hoặc đơn đã bị xóa.");
            var code = or.GetString(0);
            var curSt = or.GetString(1);
            var orderWh = or.GetInt64(2);
            var source = or.GetString(3);
            var deductStock = or.GetInt64(4) == 1;
            var orderKind = or.GetString(5);
            or.Close();

            var lockedInvs = Scalar(c, "SELECT COUNT(*) FROM invoices WHERE v7_order_id=$o AND deleted_at IS NULL AND COALESCE(is_locked,0)=1", ("$o", id));
            if (lockedInvs > 0 && !IsMainDeveloper(c, actor))
                throw new InvalidOperationException($"Đơn hàng {code} có chứng từ kế toán đã chốt số khóa sổ. Vui lòng mở khóa chứng từ trước khi xóa mềm.");

            var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            var defaultWh = orderWh > 0 ? orderWh : Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");

            void SoftVoidInv(long invId)
            {
                var payIds = new List<long>();
                using (var pq = Cmd(c, "SELECT payment_id FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId)))
                using (var pr = pq.ExecuteReader())
                {
                    while (pr.Read()) payIds.Add(pr.GetInt64(0));
                }
                Run(c, "UPDATE payment_allocations SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                    ("$now", nowIso), ("$actor", actor), ("$i", invId));
                foreach (var pid in payIds.Distinct())
                {
                    if (Scalar(c, "SELECT COUNT(*) FROM payment_allocations WHERE payment_id=$p AND deleted_at IS NULL", ("$p", pid)) == 0)
                        Run(c, "UPDATE payments SET deleted_at=$now, deleted_by=$actor WHERE id=$p AND deleted_at IS NULL", ("$now", nowIso), ("$actor", actor), ("$p", pid));
                }
                Run(c, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                    ("$now", nowIso), ("$actor", actor), ("$i", invId));
                Run(c, "UPDATE invoices SET status='VOID', deleted_at=$now, deleted_by=$actor WHERE id=$i AND deleted_at IS NULL",
                    ("$now", nowIso), ("$actor", actor), ("$i", invId));
            }

            if (curSt == "COMPLETED")
                Run(c, "UPDATE v7_orders SET status='CANCELLED' WHERE id=$o", ("$o", id));

            if (string.Equals(orderKind, "RENEWAL", StringComparison.OrdinalIgnoreCase))
            {
                var renItems = new List<(long RenId, long ActId, string PrevExp)>();
                using (var rq = Cmd(c, "SELECT id, activation_id, previous_expiry FROM renewals WHERE v7_order_id=$o AND deleted_at IS NULL", ("$o", id)))
                using (var rr = rq.ExecuteReader())
                {
                    while (rr.Read()) renItems.Add((rr.GetInt64(0), rr.GetInt64(1), rr.GetString(2)));
                }
                var renInvs = new List<long>();
                using (var iq = Cmd(c, "SELECT id FROM invoices WHERE v7_order_id=$o AND deleted_at IS NULL", ("$o", id)))
                using (var ir = iq.ExecuteReader())
                {
                    while (ir.Read()) renInvs.Add(ir.GetInt64(0));
                }
                foreach (var invId in renInvs) SoftVoidInv(invId);
                foreach (var ri in renItems)
                {
                    var rInvs = new List<long>();
                    using (var riq = Cmd(c, "SELECT id FROM invoices WHERE renewal_id=$r AND deleted_at IS NULL", ("$r", ri.RenId)))
                    using (var rir = riq.ExecuteReader())
                    {
                        while (rir.Read()) rInvs.Add(rir.GetInt64(0));
                    }
                    foreach (var rInvId in rInvs) SoftVoidInv(rInvId);
                    Run(c, "UPDATE renewals SET deleted_at=$now, deleted_by=$actor WHERE id=$r", ("$now", nowIso), ("$actor", actor), ("$r", ri.RenId));
                    var remExp = Str(c, "SELECT COALESCE((SELECT new_expiry FROM renewals WHERE activation_id=$a AND deleted_at IS NULL ORDER BY renewed_at DESC, id DESC LIMIT 1), '')", ("$a", ri.ActId));
                    var reverted = !string.IsNullOrWhiteSpace(remExp) ? remExp : ri.PrevExp;
                    var remCnt = Scalar(c, "SELECT COUNT(*) FROM renewals WHERE activation_id=$a AND deleted_at IS NULL", ("$a", ri.ActId));
                    var remLastAt = Str(c, "SELECT COALESCE((SELECT MAX(renewed_at) FROM renewals WHERE activation_id=$a AND deleted_at IS NULL), '')", ("$a", ri.ActId));
                    Run(c, "UPDATE activations SET expires_at=$exp, renewal_count=$cnt, last_renewed_at=$lat WHERE id=$a",
                        ("$exp", reverted), ("$cnt", remCnt), ("$lat", remLastAt), ("$a", ri.ActId));
                }
                Run(c, "UPDATE v7_order_lines SET renewal_id=NULL, activation_id=NULL, stock_unit_id=NULL, deleted_at=$now, deleted_by=$actor WHERE order_id=$o AND deleted_at IS NULL",
                    ("$now", nowIso), ("$actor", actor), ("$o", id));
                Run(c, "UPDATE v7_orders SET status='CANCELLED', deleted_at=$now, deleted_by=$actor WHERE id=$o",
                    ("$now", nowIso), ("$actor", actor), ("$o", id));
                SyncOpenSellerCommissions(c);
                return $"Đã xóa mềm Đơn gia hạn {code}, khôi phục hạn cũ của xe và hủy chứng từ kế toán liên quan.";
            }

            if (string.Equals(orderKind, "CONSIGNMENT", StringComparison.OrdinalIgnoreCase))
            {
                var activeChildCount = Scalar(c, @"SELECT COUNT(*) FROM v7_order_lines l
                    JOIN v7_orders oc ON oc.id = l.consumed_by_order_id
                    WHERE l.order_id=$o AND l.deleted_at IS NULL AND l.consignment_line_status='INSTALLED'
                      AND oc.deleted_at IS NULL AND oc.status<>'CANCELLED'", ("$o", id));
                if (activeChildCount > 0)
                    throw new InvalidOperationException($"Đơn ký gửi {code} đã phát sinh {activeChildCount} dòng nghiệm thu lắp đặt. Vui lòng dùng nút '↩ Thu hồi về kho' cho các thiết bị còn giữ (hoặc xóa mềm đơn nghiệm thu con trước).");

                int retSer = 0;
                var heldSids = new List<long>();
                using (var hq = Cmd(c, "SELECT COALESCE(stock_unit_id,0) FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL AND COALESCE(consignment_line_status,'HELD') IN ('','HELD')", ("$o", id)))
                using (var hr = hq.ExecuteReader())
                {
                    while (hr.Read())
                        if (hr.GetInt64(0) > 0) heldSids.Add(hr.GetInt64(0));
                }
                foreach (var hsid in heldSids.Distinct())
                {
                    Run(c, @"UPDATE stock_units
                        SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL,
                            consigned_order_id=NULL, consigned_holder_type='', consigned_supplier_id=NULL, consigned_holder_name='',
                            updated_at=CURRENT_TIMESTAMP
                        WHERE id=$s AND status IN ('CONSIGNED','TECHNICIAN')",
                        ("$w", defaultWh), ("$s", hsid));
                    if (Scalar(c, "SELECT changes()") > 0) retSer++;
                }

                long retQtyTotal = 0;
                using (var qq = Cmd(c, @"SELECT product_id, warehouse_id, location_id,
                    ABS(SUM(CASE WHEN ref_type='V7_CONSIGN_OUT' THEN delta_qty ELSE 0 END))
                    - COALESCE((SELECT SUM(q2.delta_qty) FROM quantity_movements q2 WHERE q2.ref_type='V7_CONSIGN_RETURN' AND q2.ref_id=$o AND q2.product_id=quantity_movements.product_id AND q2.warehouse_id=quantity_movements.warehouse_id AND q2.location_id=quantity_movements.location_id AND q2.deleted_at IS NULL), 0)
                    - COALESCE((SELECT SUM(l3.quantity) FROM v7_order_lines l3 JOIN products p3 ON p3.id=l3.product_id LEFT JOIN v7_orders oc ON oc.id=l3.consumed_by_order_id WHERE l3.order_id=$o AND l3.product_id=quantity_movements.product_id AND p3.is_serialized=0 AND l3.consignment_line_status='INSTALLED' AND l3.deleted_at IS NULL AND (l3.consumed_by_order_id IS NULL OR (oc.deleted_at IS NULL AND oc.status<>'CANCELLED'))), 0) AS rem
                    FROM quantity_movements
                    WHERE ref_type='V7_CONSIGN_OUT' AND ref_id=$o AND delta_qty < 0 AND deleted_at IS NULL
                    GROUP BY product_id, warehouse_id, location_id", ("$o", id)))
                using (var qr = qq.ExecuteReader())
                {
                    var qRows = new List<(long P, long W, long L, long Rem)>();
                    while (qr.Read())
                    {
                        var rem = qr.GetInt64(3);
                        if (rem > 0) qRows.Add((qr.GetInt64(0), qr.GetInt64(1), qr.GetInt64(2), rem));
                    }
                    qr.Close();
                    foreach (var rItem in qRows)
                    {
                        Run(c, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,ref_type,ref_id,note,actor_user_id)
                            VALUES('QTH-'||lower(hex(randomblob(8))),$p,$w,$l,$d,'RECEIVE','V7_CONSIGN_RETURN',$o,'Hoàn trả hàng ký gửi khi xóa mềm đơn',$u)",
                            ("$p", rItem.P), ("$w", rItem.W), ("$l", rItem.L), ("$d", rItem.Rem), ("$o", id), ("$u", actor));
                        retQtyTotal += rItem.Rem;
                    }
                }

                using (AuditRuntime.AllowCompletedOrderSync())
                {
                    Run(c, "UPDATE v7_order_lines SET stock_unit_id=NULL, consignment_line_status='RETURNED', deleted_at=$now, deleted_by=$actor WHERE order_id=$o AND deleted_at IS NULL",
                        ("$now", nowIso), ("$actor", actor), ("$o", id));
                    Run(c, "UPDATE v7_orders SET status='CANCELLED', imei=NULL, deleted_at=$now, deleted_by=$actor WHERE id=$o",
                        ("$now", nowIso), ("$actor", actor), ("$o", id));
                }
                return $"Đã xóa mềm Đơn ký gửi {code}: Hoàn trả {retSer} thiết bị IMEI{(retQtyTotal > 0 ? $" & {retQtyTotal} SP số lượng" : "")} về Kho khả dụng.";
            }

            var stockUnitIds = new HashSet<long>();
            var actList = new List<(long ActId, long Sid, long ProdId, long CustId, string Imei)>();
            using (var aq = Cmd(c, "SELECT a.id, a.stock_unit_id, a.product_id, a.customer_id, u.imei FROM activations a JOIN stock_units u ON u.id=a.stock_unit_id WHERE a.v7_order_id=$o AND a.deleted_at IS NULL", ("$o", id)))
            using (var ar = aq.ExecuteReader())
            {
                while (ar.Read())
                {
                    var sid = ar.GetInt64(1);
                    actList.Add((ar.GetInt64(0), sid, ar.GetInt64(2), ar.GetInt64(3), ar.GetString(4)));
                    if (sid > 0) stockUnitIds.Add(sid);
                }
            }

            using (var eq = Cmd(c, "SELECT stock_unit_id FROM v7_stock_effects WHERE order_id=$o AND deleted_at IS NULL", ("$o", id)))
            using (var er = eq.ExecuteReader())
            {
                while (er.Read())
                    if (!er.IsDBNull(0) && er.GetInt64(0) > 0) stockUnitIds.Add(er.GetInt64(0));
            }

            using (var lq = Cmd(c, "SELECT COALESCE(stock_unit_id, 0), COALESCE(imei, '') FROM v7_order_lines WHERE order_id=$o", ("$o", id)))
            using (var lr = lq.ExecuteReader())
            {
                var lineImeis = new List<string>();
                while (lr.Read())
                {
                    var sid = lr.GetInt64(0);
                    var imei = lr.GetString(1).Trim();
                    if (sid > 0) stockUnitIds.Add(sid);
                    else if (!string.IsNullOrWhiteSpace(imei) && imei != "CHỜ-NHẬP-IMEI") lineImeis.Add(imei);
                }
                lr.Close();
                foreach (var imei in lineImeis)
                {
                    var sid = Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE UPPER(TRIM(imei))=UPPER($i) AND deleted_at IS NULL LIMIT 1), 0)", ("$i", imei));
                    if (sid > 0)
                    {
                        ReclaimAnonymouslyHeldStockUnitIfNeeded(c, sid, defaultWh, actor);
                        var ownedByOther = Scalar(c, "SELECT COUNT(*) FROM activations a WHERE a.stock_unit_id=$s AND COALESCE(a.v7_order_id,0)<>$o AND a.deleted_at IS NULL", ("$s", sid), ("$o", id)) > 0
                            || Scalar(c, "SELECT COUNT(*) FROM v7_order_lines l2 JOIN v7_orders o2 ON o2.id=l2.order_id WHERE l2.stock_unit_id=$s AND o2.id<>$o AND o2.status='COMPLETED' AND o2.deleted_at IS NULL AND l2.deleted_at IS NULL", ("$s", sid), ("$o", id)) > 0;
                        if (!ownedByOther) stockUnitIds.Add(sid);
                    }
                }
            }

            foreach (var act in actList)
            {
                var renIds = new List<long>();
                using (var rq = Cmd(c, "SELECT id FROM renewals WHERE activation_id=$a AND deleted_at IS NULL", ("$a", act.ActId)))
                using (var rr = rq.ExecuteReader())
                {
                    while (rr.Read()) renIds.Add(rr.GetInt64(0));
                }
                foreach (var rId in renIds)
                {
                    var rInvs = new List<long>();
                    using (var riq = Cmd(c, "SELECT id FROM invoices WHERE renewal_id=$r AND deleted_at IS NULL", ("$r", rId)))
                    using (var rir = riq.ExecuteReader())
                    {
                        while (rir.Read()) rInvs.Add(rir.GetInt64(0));
                    }
                    foreach (var rInvId in rInvs) SoftVoidInv(rInvId);
                    Run(c, "UPDATE renewals SET deleted_at=$now, deleted_by=$actor WHERE id=$r", ("$now", nowIso), ("$actor", actor), ("$r", rId));
                }

                // Tách archive stock_unit cho bản ghi activations xóa mềm để giải phóng UNIQUE(stock_unit_id)
                Run(c, @"INSERT INTO stock_units(product_id,imei,status,warehouse_id,customer_id,employee_id,created_at,updated_at,deleted_at,deleted_by)
                    VALUES($p,$imei,'INSTALLED',NULL,$c,NULL,datetime('now'),datetime('now'),$now,$actor)",
                    ("$p", act.ProdId), ("$imei", $"{act.Imei}#ORDDEL#{act.ActId}"), ("$c", act.CustId), ("$now", nowIso), ("$actor", actor));
                var archId = Scalar(c, "SELECT last_insert_rowid()");
                Run(c, "UPDATE activations SET stock_unit_id=$arch, status='DISABLED', deleted_at=$now, deleted_by=$actor WHERE id=$a",
                    ("$arch", archId), ("$now", nowIso), ("$actor", actor), ("$a", act.ActId));
            }

            int returnedImeiCount = 0;
            foreach (var sid in stockUnitIds)
            {
                DetachStockEffectToArchive(c, sid, actor);
                Run(c, @"UPDATE inventory_transaction_lines SET deleted_at=$now, deleted_by=$actor
                    WHERE stock_unit_id=$s AND deleted_at IS NULL
                      AND transaction_id IN (SELECT id FROM inventory_transactions WHERE movement_type='SALE_OUT')",
                    ("$now", nowIso), ("$actor", actor), ("$s", sid));

                var hasSupplierOrReceive = deductStock
                    || Scalar(c, "SELECT CASE WHEN supplier_id IS NOT NULL THEN 1 ELSE 0 END FROM stock_units WHERE id=$s", ("$s", sid)) == 1
                    || Scalar(c, "SELECT COUNT(*) FROM inventory_transaction_lines l JOIN inventory_transactions tx ON tx.id=l.transaction_id WHERE l.stock_unit_id=$s AND tx.movement_type='RECEIVE'", ("$s", sid)) > 0;
                if (hasSupplierOrReceive)
                {
                    Run(c, "UPDATE stock_units SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, consigned_order_id=NULL, consigned_holder_type='', consigned_supplier_id=NULL, consigned_holder_name='', deleted_at=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$s",
                        ("$w", defaultWh), ("$s", sid));
                    returnedImeiCount++;
                }
                else
                {
                    Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id, deleted_at=$now, deleted_by=$actor WHERE id=$s",
                        ("$now", nowIso), ("$actor", actor), ("$s", sid));
                }
            }

            // Hoàn trả tồn kho Số lượng (quantity_movements) nếu đơn đã từng xuất
            var qtyIssues = new List<(long ProdId, long WhId, long LocId, long IssuedQty)>();
            using (var qq = Cmd(c, @"SELECT product_id, warehouse_id, location_id, ABS(SUM(delta_qty))
                FROM quantity_movements
                WHERE ref_type='V7_ORDER' AND ref_id=$o AND delta_qty < 0 AND deleted_at IS NULL
                GROUP BY product_id, warehouse_id, location_id", ("$o", id)))
            using (var qr = qq.ExecuteReader())
            {
                while (qr.Read())
                {
                    var qVal = qr.GetInt64(3);
                    if (qVal > 0) qtyIssues.Add((qr.GetInt64(0), qr.GetInt64(1), qr.GetInt64(2), qVal));
                }
            }
            foreach (var qi in qtyIssues)
            {
                var alreadyReversed = Scalar(c, "SELECT COUNT(*) FROM quantity_movements WHERE ref_type='V7_ORDER_CANCEL' AND ref_id=$o AND product_id=$p AND deleted_at IS NULL",
                    ("$o", id), ("$p", qi.ProdId)) > 0;
                if (!alreadyReversed)
                {
                    Run(c, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,ref_type,ref_id,note,actor_user_id)
                        VALUES('QR-'||lower(hex(randomblob(8))),$p,$w,$l,$d,'RECEIVE','V7_ORDER_CANCEL',$o,$note,$u)",
                        ("$p", qi.ProdId), ("$w", qi.WhId), ("$l", qi.LocId), ("$d", qi.IssuedQty), ("$o", id),
                        ("$note", $"Hoàn nhập kho do xóa mềm đơn {code}"), ("$u", actor));
                }
            }

            var ordInvIds = new List<long>();
            using (var iq = Cmd(c, "SELECT id FROM invoices WHERE v7_order_id=$o AND deleted_at IS NULL", ("$o", id)))
            using (var ir = iq.ExecuteReader())
            {
                while (ir.Read()) ordInvIds.Add(ir.GetInt64(0));
            }
            foreach (var invId in ordInvIds) SoftVoidInv(invId);

            var parentKgId = Scalar(c, "SELECT COALESCE(parent_consignment_order_id,0) FROM v7_orders WHERE id=$o", ("$o", id));
            Run(c, "UPDATE v7_order_lines SET imei=NULL, stock_unit_id=NULL, activation_id=NULL, deleted_at=$now, deleted_by=$actor WHERE order_id=$o AND deleted_at IS NULL",
                ("$now", nowIso), ("$actor", actor), ("$o", id));
            Run(c, "UPDATE v7_orders SET status='CANCELLED', imei=NULL, deleted_at=$now, deleted_by=$actor WHERE id=$o",
                ("$now", nowIso), ("$actor", actor), ("$o", id));
            if (parentKgId > 0)
            {
                using (AuditRuntime.AllowCompletedOrderSync())
                {
                    // Đối với sản phẩm số lượng (không IMEI, VD: Camera CM035) nghiệm thu từ đơn ký gửi KG7: khi xóa mềm đơn nghiệm thu con, cộng trả số lượng về kho của đơn KG7
                    var kgNonSerReturns = new List<(long ProdId, long Qty)>();
                    using (var kq = Cmd(c, @"SELECT l.product_id, COALESCE(SUM(l.quantity), 0)
                        FROM v7_order_lines l JOIN products p ON p.id=l.product_id
                        WHERE l.order_id=$kg AND l.consumed_by_order_id=$o AND l.deleted_at IS NULL AND p.is_serialized=0
                        GROUP BY l.product_id", ("$kg", parentKgId), ("$o", id)))
                    using (var kr = kq.ExecuteReader())
                    {
                        while (kr.Read())
                        {
                            var q = kr.GetInt64(1);
                            if (q > 0) kgNonSerReturns.Add((kr.GetInt64(0), q));
                        }
                    }
                    foreach (var (retProdId, retQty) in kgNonSerReturns)
                    {
                        var kgOrigWh = Scalar(c, "SELECT COALESCE((SELECT warehouse_id FROM quantity_movements WHERE ref_type='V7_CONSIGN_OUT' AND ref_id=$kg AND product_id=$p AND deleted_at IS NULL ORDER BY id LIMIT 1), $defWh)",
                            ("$kg", parentKgId), ("$p", retProdId), ("$defWh", defaultWh));
                        var kgOrigLoc = Scalar(c, "SELECT COALESCE((SELECT location_id FROM quantity_movements WHERE ref_type='V7_CONSIGN_OUT' AND ref_id=$kg AND product_id=$p AND warehouse_id=$w AND deleted_at IS NULL ORDER BY id LIMIT 1), (SELECT id FROM warehouse_locations WHERE warehouse_id=$w AND is_active=1 AND deleted_at IS NULL ORDER BY CASE WHEN code='MAIN' THEN 0 ELSE 1 END, id LIMIT 1), 0)",
                            ("$kg", parentKgId), ("$p", retProdId), ("$w", kgOrigWh));
                        if (kgOrigLoc > 0)
                        {
                            Run(c, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,ref_type,ref_id,note,actor_user_id)
                                VALUES('QTH-'||lower(hex(randomblob(8))),$p,$w,$l,$d,'RECEIVE','V7_CONSIGN_RETURN',$kg,$note,$u)",
                                ("$p", retProdId), ("$w", kgOrigWh), ("$l", kgOrigLoc), ("$d", retQty), ("$kg", parentKgId),
                                ("$note", $"Hoàn trả hàng ký gửi về kho do xóa mềm đơn nghiệm thu {code}"), ("$u", actor));
                        }
                    }

                    Run(c, "UPDATE v7_order_lines SET consignment_line_status='RETURNED', consumed_by_order_id=NULL, returned_at=$at, returned_warehouse_id=$w WHERE order_id=$kg AND consumed_by_order_id=$o AND deleted_at IS NULL",
                        ("$at", VnDateTimeHelper.NowVn.ToString("dd/MM/yyyy HH:mm")), ("$w", defaultWh), ("$kg", parentKgId), ("$o", id));
                    RefreshConsignmentOrderStatus(c, parentKgId);
                }
            }

            SyncOpenSellerCommissions(c);
            return $"Đã xóa mềm đơn hàng {code}: Đã hoàn trả {returnedImeiCount} thiết bị IMEI{(qtyIssues.Count > 0 ? $" & {qtyIssues.Sum(x => x.IssuedQty)} SP số lượng" : "")} về lại Kho để thực hiện đơn khác.";
        });

        DemoDb.NotifyDevicesChanged();
        return msg;
    }

    private static void SyncOpenSellerCommissions(SqliteConnection c)
    {
        using var sq = Cmd(c, @"SELECT s.id, s.code, s.full_name, COALESCE(s.order_commission_vnd,0), COALESCE(s.renewal_commission_vnd,0),
            (SELECT COALESCE(SUM(o.quantity),0) FROM v7_orders o LEFT JOIN customers cu ON cu.id=o.customer_id
             WHERE o.deleted_at IS NULL AND o.status='COMPLETED' AND COALESCE(o.order_kind,'INSTALL') NOT IN ('RENEWAL','CONSIGNMENT') AND COALESCE(o.unit_price_vnd,0)>0
               AND (COALESCE(o.seller_record_id, cu.seller_id)=s.id OR (o.seller_record_id IS NULL AND (o.sale_source LIKE '%'||s.code||'%' OR o.sale_source LIKE '%'||s.full_name||'%'))))
            + (SELECT COALESCE(SUM(il.quantity),0) FROM invoices i JOIN invoice_lines il ON il.invoice_id=i.id JOIN products p ON p.id=il.product_id JOIN customers cu ON cu.id=i.customer_id
               WHERE i.deleted_at IS NULL AND il.deleted_at IS NULL AND i.invoice_type='SALE' AND i.v7_order_id IS NULL AND i.invoice_no NOT LIKE 'HD-KH%' AND p.is_serialized=1 AND i.status<>'VOID' AND cu.seller_id=s.id) AS dev_qty,
            (SELECT COUNT(*) FROM renewals r JOIN activations a ON a.id=r.activation_id
             WHERE r.deleted_at IS NULL AND a.deleted_at IS NULL
               AND (r.seller_id=s.id OR (r.seller_id IS NULL AND (r.seller_name LIKE '%'||s.code||'%' OR r.seller_name LIKE '%'||s.full_name||'%')))) AS ren_cnt
            FROM v7_sellers s WHERE s.deleted_at IS NULL");
        using var sr = sq.ExecuteReader();
        var sellers = new List<(long Id, string Code, string Name, long OrderRate, long RenRate, long DevQty, long RenCnt)>();
        while (sr.Read())
            sellers.Add((sr.GetInt64(0), sr.GetString(1), sr.GetString(2), sr.GetInt64(3), sr.GetInt64(4), sr.GetInt64(5), sr.GetInt64(6)));
        sr.Close();

        foreach (var s in sellers)
        {
            var openCommInvId = Scalar(c, @"SELECT COALESCE((SELECT id FROM invoices
                WHERE invoice_type='COMMISSION' AND status='OPEN' AND is_locked=0 AND deleted_at IS NULL
                  AND (notes LIKE '%'||$code||'%' OR notes LIKE '%'||$name||'%') LIMIT 1), 0)",
                ("$code", s.Code), ("$name", s.Name));
            if (openCommInvId > 0)
            {
                var est = s.DevQty * s.OrderRate + s.RenCnt * s.RenRate;
                var desc = $"Chi hoa hồng cuối kỳ cho NV bán hàng {s.Name} ({s.Code}): {s.DevQty} thiết bị hoàn thành + {s.RenCnt} lượt gia hạn.";
                Run(c, "UPDATE invoices SET amount_vnd=$amt, notes=$notes WHERE id=$id",
                    ("$amt", est), ("$notes", $"{s.Name} ({s.Code}) — {desc}"), ("$id", openCommInvId));
                Run(c, "UPDATE invoice_lines SET description=$desc, quantity=1, unit_price_vnd=$amt WHERE invoice_id=$id AND deleted_at IS NULL",
                    ("$desc", desc), ("$amt", est), ("$id", openCommInvId));
            }
        }
    }

    public bool CanToggleCompletedOrderStockActor(long actor)
    {
        if (actor <= 0) return false;
        using var c = Open();
        if (IsAdmin(c, actor)) return true;
        return Scalar(c, @"SELECT COUNT(*) FROM user_roles ur JOIN roles r ON r.id=ur.role_id
            WHERE ur.user_id=$u AND ur.deleted_at IS NULL
              AND r.code IN ('MANAGER','ACCOUNTANT','CSKH','WAREHOUSE')", ("$u", actor)) > 0;
    }

    private static int ApplyCompletedOrderStockModeTransition(
        SqliteConnection c,
        long actor,
        long orderId,
        bool oldDeductStock,
        bool newDeductStock,
        long oldWarehouseId,
        long effWarehouse,
        long effCustomerId,
        string orderCode)
    {
        if (oldDeductStock == newDeductStock) return 0;

        var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var actorParam = actor > 0 ? (object)actor : DBNull.Value;
        var lines = new List<(long LineId, long ProductId, string ProductName, bool IsSerialized, long Qty, long UnitCost, string OldImei, long StockUnitId, string ProductKind)>();
        using (var lq = Cmd(c, @"SELECT l.id, l.product_id, p.name, p.is_serialized, l.quantity, l.unit_cost_snapshot_vnd,
            COALESCE(l.imei,''), COALESCE(l.stock_unit_id,0), COALESCE(m.product_kind,'GOODS')
            FROM v7_order_lines l JOIN products p ON p.id=l.product_id
            LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
            WHERE l.order_id=$o AND l.deleted_at IS NULL ORDER BY l.id", ("$o", orderId)))
        using (var lr = lq.ExecuteReader())
        {
            while (lr.Read())
                lines.Add((lr.GetInt64(0), lr.GetInt64(1), lr.GetString(2), lr.GetInt64(3) == 1, lr.GetInt64(4), lr.GetInt64(5), lr.GetString(6), lr.GetInt64(7), lr.GetString(8)));
        }

        int changedCount = 0;
        if (oldDeductStock && !newDeductStock)
        {
            // Chuyển từ Trừ tồn kho -> Không trừ tồn kho: hoàn trả toàn bộ thiết bị / số lượng về Kho (an toàn với trigger soft-delete)
            var stockIds = new HashSet<long>();
            using (var eq = Cmd(c, "SELECT stock_unit_id FROM v7_stock_effects WHERE order_id=$o AND deleted_at IS NULL", ("$o", orderId)))
            using (var er = eq.ExecuteReader())
            {
                while (er.Read())
                    if (!er.IsDBNull(0) && er.GetInt64(0) > 0) stockIds.Add(er.GetInt64(0));
            }
            foreach (var ln in lines)
                if (ln.StockUnitId > 0) stockIds.Add(ln.StockUnitId);

            var restoreWh = oldWarehouseId > 0 ? oldWarehouseId : effWarehouse;
            foreach (var sid in stockIds)
            {
                long txWh = restoreWh;
                using (var txq = Cmd(c, @"SELECT l.id, COALESCE(tx.warehouse_id, 0)
                    FROM inventory_transaction_lines l JOIN inventory_transactions tx ON tx.id=l.transaction_id
                    WHERE l.stock_unit_id=$s AND l.deleted_at IS NULL AND tx.deleted_at IS NULL AND tx.movement_type='SALE_OUT'", ("$s", sid)))
                using (var txr = txq.ExecuteReader())
                {
                    var delLineIds = new List<long>();
                    while (txr.Read())
                    {
                        delLineIds.Add(txr.GetInt64(0));
                        if (txr.GetInt64(1) > 0) txWh = txr.GetInt64(1);
                    }
                    txr.Close();
                    foreach (var tlId in delLineIds)
                    {
                        Run(c, "UPDATE inventory_transaction_lines SET deleted_at=$now, deleted_by=$actor WHERE id=$id AND deleted_at IS NULL",
                            ("$now", nowIso), ("$actor", actorParam), ("$id", tlId));
                    }
                }

                DetachStockEffectToArchive(c, sid, actor > 0 ? actor : null);

                var hasAct = Scalar(c, "SELECT COUNT(*) FROM activations WHERE stock_unit_id=$s AND deleted_at IS NULL", ("$s", sid)) > 0;
                if (!hasAct)
                {
                    // Đơn chưa kích hoạt IMEI (CHỜ-NHẬP-IMEI): hoàn trả cả thiết bị KHO-% lẫn IMEI thật trong kho về lại IN_STOCK
                    Run(c, "UPDATE stock_units SET status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, deleted_at=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$s",
                        ("$w", txWh), ("$s", sid));
                    Run(c, "UPDATE v7_order_lines SET stock_unit_id=NULL, unit_cost_snapshot_vnd=0 WHERE order_id=$o AND stock_unit_id=$s",
                        ("$o", orderId), ("$s", sid));
                    changedCount++;
                }
                else
                {
                    // Đơn đã có IMEI kích hoạt trên xe: nếu bản ghi stock_units gốc là thiết bị nhập kho TNM, tách xe kích hoạt sang bản ghi độc lập và trả suất kho về IN_STOCK
                    var hasReceive = Scalar(c, @"SELECT COUNT(*) FROM inventory_transaction_lines l
                        JOIN inventory_transactions tx ON tx.id=l.transaction_id
                        WHERE l.stock_unit_id=$s AND l.deleted_at IS NULL AND tx.deleted_at IS NULL AND tx.movement_type='RECEIVE'", ("$s", sid)) > 0
                        || Scalar(c, "SELECT CASE WHEN supplier_id IS NOT NULL THEN 1 ELSE 0 END FROM stock_units WHERE id=$s", ("$s", sid)) == 1;

                    if (hasReceive)
                    {
                        var origProdId = Scalar(c, "SELECT product_id FROM stock_units WHERE id=$s", ("$s", sid));
                        var curImei = Str(c, "SELECT COALESCE(imei,'') FROM stock_units WHERE id=$s", ("$s", sid));
                        var slotImei = $"KHO-{origProdId}-HOAN-{sid}";
                        Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE UPPER(TRIM(imei))=UPPER($slot) AND id<>$s AND deleted_at IS NOT NULL",
                            ("$slot", slotImei), ("$s", sid));
                        Run(c, "UPDATE stock_units SET imei=$slot, status='IN_STOCK', warehouse_id=$w, customer_id=NULL, employee_id=NULL, deleted_at=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$s",
                            ("$slot", slotImei), ("$w", txWh), ("$s", sid));

                        Run(c, "INSERT INTO stock_units(product_id,imei,status,customer_id) VALUES($p,$imei,'INSTALLED',$c)",
                            ("$p", origProdId), ("$imei", curImei), ("$c", effCustomerId));
                        var newActUnitId = Scalar(c, "SELECT last_insert_rowid()");
                        Run(c, "UPDATE activations SET stock_unit_id=$newSid WHERE stock_unit_id=$oldSid AND deleted_at IS NULL",
                            ("$newSid", newActUnitId), ("$oldSid", sid));
                        Run(c, "UPDATE v7_order_lines SET stock_unit_id=$newSid, unit_cost_snapshot_vnd=0 WHERE order_id=$o AND stock_unit_id=$oldSid",
                            ("$newSid", newActUnitId), ("$o", orderId), ("$oldSid", sid));
                        changedCount++;
                    }
                    else
                    {
                        Run(c, "UPDATE v7_order_lines SET unit_cost_snapshot_vnd=0 WHERE order_id=$o AND stock_unit_id=$s",
                            ("$o", orderId), ("$s", sid));
                    }
                }
            }

            // Hoàn trả tồn kho Số lượng (quantity_movements) bằng bút toán bù trừ hợp lệ (append-only ledger)
            var qtyIssues = new List<(long ProdId, long WhId, long LocId, long NetIssued)>();
            using (var qq = Cmd(c, @"SELECT product_id, warehouse_id, location_id, -(SUM(delta_qty)) AS net_issued
                FROM quantity_movements
                WHERE ref_type IN ('V7_ORDER','V7_ORDER_CANCEL') AND ref_id=$o AND deleted_at IS NULL
                GROUP BY product_id, warehouse_id, location_id
                HAVING net_issued > 0", ("$o", orderId)))
            using (var qr = qq.ExecuteReader())
            {
                while (qr.Read())
                    qtyIssues.Add((qr.GetInt64(0), qr.GetInt64(1), qr.GetInt64(2), qr.GetInt64(3)));
            }
            foreach (var qi in qtyIssues)
            {
                Run(c, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,ref_type,ref_id,note,actor_user_id)
                    VALUES('QR-'||lower(hex(randomblob(8))),$p,$w,$l,$d,'RECEIVE','V7_ORDER_CANCEL',$o,$note,$u)",
                    ("$p", qi.ProdId), ("$w", qi.WhId), ("$l", qi.LocId), ("$d", qi.NetIssued), ("$o", orderId),
                    ("$note", $"Hoàn kho do chuyển đơn {orderCode} sang Không trừ tồn kho"), ("$u", actor));
                changedCount += (int)qi.NetIssued;
            }
        }
        else if (!oldDeductStock && newDeductStock)
        {
            // Chuyển từ Không trừ tồn kho -> Trừ tồn kho: kiểm tra tồn khả dụng và ghi nhận xuất kho
            var dayVn = VnDateTimeHelper.TodayVn.ToString("yyyy-MM-dd");
            long? saleOutTxId = null;
            foreach (var ln in lines)
            {
                var stdCost = Scalar(c, @"SELECT COALESCE(
                    (SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp WHERE gp.product_id=$p AND gp.deleted_at IS NULL AND gp.unit_cost_vnd>0 AND gp.effective_from<=$d ORDER BY gp.effective_from DESC,gp.id DESC LIMIT 1),
                    NULLIF((SELECT base_cost_vnd FROM products WHERE id=$p), 0),
                    0)", ("$p", ln.ProductId), ("$d", dayVn));

                if (ln.IsSerialized)
                {
                    if (ln.StockUnitId <= 0)
                    {
                        using var findSlot = Cmd(c, @"SELECT id, COALESCE(warehouse_id, $w) FROM stock_units
                            WHERE product_id=$p AND status='IN_STOCK' AND deleted_at IS NULL
                            ORDER BY CASE WHEN warehouse_id=$w THEN 0 ELSE 1 END,
                                     CASE WHEN imei LIKE 'KHO-%' THEN 0 ELSE 1 END, id DESC LIMIT 1",
                            ("$p", ln.ProductId), ("$w", effWarehouse));
                        using var sr = findSlot.ExecuteReader();
                        if (!sr.Read())
                            throw new InvalidOperationException($"Sản phẩm '{ln.ProductName}' hiện không đủ tồn kho khả dụng (Tồn = 0) để chuyển sang chế độ Trừ tồn kho.");
                        var slotId = sr.GetInt64(0);
                        var txWh = sr.IsDBNull(1) ? effWarehouse : sr.GetInt64(1);
                        sr.Close();

                        if (!saleOutTxId.HasValue)
                        {
                            var txCode = "XK-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
                            Run(c, "INSERT INTO inventory_transactions(code,movement_type,warehouse_id,customer_id,actor_user_id,notes) VALUES($code,'SALE_OUT',$w,$c,$actor,$note)",
                                ("$code", txCode), ("$w", txWh), ("$c", effCustomerId), ("$actor", actor), ("$note", $"Xuất kho bổ sung đơn {orderCode}"));
                            saleOutTxId = Scalar(c, "SELECT last_insert_rowid()");
                        }
                        var slotProdId = Scalar(c, "SELECT COALESCE((SELECT product_id FROM stock_units WHERE id=$sid), $p)", ("$sid", slotId), ("$p", ln.ProductId));
                        Run(c, "INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd) VALUES($t,$s,$p,$cost)",
                            ("$t", saleOutTxId.Value), ("$s", slotId), ("$p", slotProdId), ("$cost", stdCost));
                        Run(c, "UPDATE stock_units SET status='INSTALLED', warehouse_id=NULL, customer_id=$c, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$id",
                            ("$c", effCustomerId), ("$id", slotId));
                        UpsertStockEffect(c, orderId, slotId);
                        Run(c, "UPDATE v7_order_lines SET stock_unit_id=$sid, unit_cost_snapshot_vnd=$cost WHERE id=$lid",
                            ("$sid", slotId), ("$cost", stdCost), ("$lid", ln.LineId));
                        changedCount++;
                    }
                    else
                    {
                        var alreadyDeducted = Scalar(c, "SELECT COUNT(*) FROM v7_stock_effects WHERE order_id=$o AND stock_unit_id=$s AND deleted_at IS NULL",
                            ("$o", orderId), ("$s", ln.StockUnitId)) > 0;
                        if (!alreadyDeducted)
                        {
                            var targetProdId = Scalar(c, "SELECT COALESCE((SELECT product_id FROM stock_units WHERE id=$s), $p)", ("$s", ln.StockUnitId), ("$p", ln.ProductId));
                            var curImei = Str(c, "SELECT COALESCE(imei,'') FROM stock_units WHERE id=$s", ("$s", ln.StockUnitId));
                            var unitAlreadyHasReceive = Scalar(c, @"SELECT COUNT(*) FROM inventory_transaction_lines l
                                JOIN inventory_transactions tx ON tx.id=l.transaction_id
                                WHERE l.stock_unit_id=$s AND l.deleted_at IS NULL AND tx.deleted_at IS NULL AND tx.movement_type='RECEIVE'", ("$s", ln.StockUnitId)) > 0;

                            long finalSid = ln.StockUnitId;
                            long txWh = effWarehouse;
                            if (!unitAlreadyHasReceive)
                            {
                                using var findKho = Cmd(c, @"SELECT id, COALESCE(warehouse_id, $w) FROM stock_units
                                    WHERE product_id=$p AND imei LIKE 'KHO-%' AND status='IN_STOCK' AND deleted_at IS NULL
                                    ORDER BY CASE WHEN warehouse_id=$w THEN 0 ELSE 1 END,
                                             CASE WHEN imei LIKE 'KHO-%-HOAN-%' THEN 0 ELSE 1 END, id DESC LIMIT 1",
                                    ("$p", targetProdId), ("$w", effWarehouse));
                                using var kr = findKho.ExecuteReader();
                                if (!kr.Read())
                                    throw new InvalidOperationException($"Mã IMEI '{curImei}' là thiết bị ngoài kho (và sản phẩm '{ln.ProductName}' hiện không có suất tồn kho chung chưa gán IMEI) nên không thể chuyển sang Trừ tồn kho.");
                                var khoSlotId = kr.GetInt64(0);
                                txWh = kr.IsDBNull(1) ? effWarehouse : kr.GetInt64(1);
                                kr.Close();

                                Run(c, "UPDATE stock_units SET imei = imei || '#MRG#' || id, deleted_at=$now, deleted_by=$actor WHERE id=$oldSid",
                                    ("$now", nowIso), ("$actor", actorParam), ("$oldSid", ln.StockUnitId));
                                Run(c, "UPDATE stock_units SET imei=$imei, status='INSTALLED', warehouse_id=NULL, customer_id=$c, employee_id=NULL, updated_at=CURRENT_TIMESTAMP WHERE id=$slot",
                                    ("$imei", curImei), ("$c", effCustomerId), ("$slot", khoSlotId));
                                Run(c, "UPDATE activations SET stock_unit_id=$slot WHERE stock_unit_id=$oldSid AND deleted_at IS NULL",
                                    ("$slot", khoSlotId), ("$oldSid", ln.StockUnitId));
                                Run(c, "UPDATE v7_order_lines SET stock_unit_id=$slot, unit_cost_snapshot_vnd=$cost WHERE id=$lid",
                                    ("$slot", khoSlotId), ("$cost", stdCost), ("$lid", ln.LineId));
                                finalSid = khoSlotId;
                            }
                            else
                            {
                                Run(c, "UPDATE v7_order_lines SET unit_cost_snapshot_vnd=$cost WHERE id=$lid",
                                    ("$cost", stdCost), ("$lid", ln.LineId));
                            }

                            if (!saleOutTxId.HasValue)
                            {
                                var txCode = "XK-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
                                Run(c, "INSERT INTO inventory_transactions(code,movement_type,warehouse_id,customer_id,actor_user_id,notes) VALUES($code,'SALE_OUT',$w,$c,$actor,$note)",
                                    ("$code", txCode), ("$w", txWh), ("$c", effCustomerId), ("$actor", actor), ("$note", $"Xuất kho bổ sung đơn {orderCode}"));
                                saleOutTxId = Scalar(c, "SELECT last_insert_rowid()");
                            }
                            Run(c, "INSERT INTO inventory_transaction_lines(transaction_id,stock_unit_id,product_id,unit_cost_snapshot_vnd) VALUES($t,$s,$p,$cost)",
                                ("$t", saleOutTxId.Value), ("$s", finalSid), ("$p", targetProdId), ("$cost", stdCost));
                            UpsertStockEffect(c, orderId, finalSid);
                            changedCount++;
                        }
                    }
                }
                else if (ln.ProductKind == "GOODS")
                {
                    long targetWh = effWarehouse;
                    var locId = Scalar(c, @"SELECT l.id FROM warehouse_locations l
                        WHERE l.warehouse_id=$w AND l.is_active=1 AND l.deleted_at IS NULL
                        ORDER BY CASE WHEN (SELECT COALESCE(SUM(delta_qty),0) FROM quantity_movements q WHERE q.product_id=$p AND q.warehouse_id=$w AND q.location_id=l.id AND q.deleted_at IS NULL) >= $q THEN 0 ELSE 1 END,
                                 CASE WHEN l.code='MAIN' THEN 0 ELSE 1 END, l.id LIMIT 1",
                        ("$w", targetWh), ("$p", ln.ProductId), ("$q", ln.Qty));
                    var curQty = locId > 0
                        ? Scalar(c, "SELECT COALESCE(SUM(delta_qty),0) FROM quantity_movements WHERE product_id=$p AND warehouse_id=$w AND location_id=$l AND deleted_at IS NULL",
                            ("$p", ln.ProductId), ("$w", targetWh), ("$l", locId))
                        : 0;
                    if (curQty < ln.Qty)
                    {
                        using var findLoc = Cmd(c, @"SELECT warehouse_id, location_id, COALESCE(SUM(delta_qty),0) AS bal
                            FROM quantity_movements WHERE product_id=$p AND deleted_at IS NULL
                            GROUP BY warehouse_id, location_id HAVING bal >= $q
                            ORDER BY CASE WHEN warehouse_id=$w THEN 0 ELSE 1 END, bal DESC LIMIT 1",
                            ("$p", ln.ProductId), ("$q", ln.Qty), ("$w", effWarehouse));
                        using var lrLoc = findLoc.ExecuteReader();
                        if (lrLoc.Read())
                        {
                            targetWh = lrLoc.GetInt64(0);
                            locId = lrLoc.GetInt64(1);
                            curQty = lrLoc.GetInt64(2);
                        }
                    }
                    if (locId <= 0 || curQty < ln.Qty)
                        throw new InvalidOperationException($"Sản phẩm '{ln.ProductName}' không đủ tồn kho để trừ ({curQty}/{ln.Qty}).");
                    Run(c, @"INSERT INTO quantity_movements(document_no,product_id,warehouse_id,location_id,delta_qty,movement_type,ref_type,ref_id,note,actor_user_id)
                        VALUES('Q-'||lower(hex(randomblob(8))),$p,$w,$l,$d,'ISSUE','V7_ORDER',$o,$note,$u)",
                        ("$p", ln.ProductId), ("$w", targetWh), ("$l", locId), ("$d", -ln.Qty), ("$o", orderId),
                        ("$note", $"Xuất kho bổ sung đơn {orderCode}"), ("$u", actor));
                    changedCount += (int)ln.Qty;
                }
            }
        }

        return changedCount;
    }

    public string ToggleCompletedOrderStockDeduction(long actor, long id, bool deductStock, long? warehouseId = null)
    {
        var resultMsg = Tx(actor, c =>
        {
            Role(c, actor, "ADMIN", "MANAGER", "ACCOUNTANT", "CSKH", "WAREHOUSE");

            if (Status(c, id) != "COMPLETED")
                throw new InvalidOperationException("Đơn hàng chưa hoàn thành. Vui lòng tích/bỏ tích 'Không trừ tồn kho' và bấm Lưu thông tin ở bên dưới.");

            if (Scalar(c, "SELECT COUNT(*) FROM invoices WHERE v7_order_id=$id AND deleted_at IS NULL AND COALESCE(is_locked,0)=1", ("$id", id)) > 0 && !IsMainDeveloper(c, actor))
                throw new InvalidOperationException("Đơn hàng đã có chứng từ kế toán chốt số / khóa sổ. Vui lòng mở khóa chứng từ bên Công nợ & Kế toán trước khi đổi chế độ trừ kho.");

            long custId, oldWh;
            bool oldDeduct;
            string orderCode, orderKind;
            using (var oq = Cmd(c, "SELECT customer_id, COALESCE(warehouse_id,0), COALESCE(deduct_stock,1), COALESCE(code,''), COALESCE(order_kind,'INSTALL') FROM v7_orders WHERE id=$id AND deleted_at IS NULL", ("$id", id)))
            using (var or = oq.ExecuteReader())
            {
                if (!or.Read()) throw new InvalidOperationException("Không tìm thấy đơn hàng.");
                custId = or.GetInt64(0);
                oldWh = or.GetInt64(1);
                oldDeduct = or.GetInt64(2) == 1;
                orderCode = or.GetString(3);
                orderKind = or.GetString(4);
            }
            if (string.Equals(orderKind, "RENEWAL", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Đơn gia hạn không có nghiệp vụ xuất/trừ kho thiết bị.");

            if (oldDeduct == deductStock)
                return $"Đơn {orderCode} hiện đã ở chế độ {(deductStock ? "Trừ tồn kho" : "Không trừ tồn kho")}.";

            var defaultWh = Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");
            var effWh = (warehouseId is > 0 && Scalar(c, "SELECT COUNT(*) FROM warehouses WHERE id=$w AND deleted_at IS NULL", ("$w", warehouseId.Value)) > 0)
                ? warehouseId.Value
                : (oldWh > 0 ? oldWh : defaultWh);

            int changedQty;
            using (AuditRuntime.AllowCompletedOrderSync())
            {
                changedQty = ApplyCompletedOrderStockModeTransition(c, actor, id, oldDeduct, deductStock, oldWh, effWh, custId, orderCode);
                var newOrderCost = deductStock
                    ? Scalar(c, "SELECT COALESCE(SUM(quantity * unit_cost_snapshot_vnd), 0) FROM v7_order_lines WHERE order_id=$o AND deleted_at IS NULL", ("$o", id))
                    : 0;
                Run(c, "UPDATE v7_orders SET deduct_stock=$d, warehouse_id=CASE WHEN $d=1 THEN $w ELSE warehouse_id END, unit_cost_snapshot_vnd=$cost WHERE id=$id",
                    ("$d", deductStock ? 1 : 0), ("$w", effWh), ("$cost", newOrderCost), ("$id", id));
                GroupPriceResolver.SyncPartnerOrderSupplierInvoices(c, null, id, actor, IsMainDeveloper(c, actor));
            }

            Event(c, id, actor, deductStock ? "STOCK_DEDUCT_ENABLED" : "STOCK_DEDUCT_DISABLED");
            if (!IsMainDeveloper(c, actor))
            {
                var actorLbl = Str(c, "SELECT CASE WHEN COALESCE(TRIM(display_name),'')<>'' THEN TRIM(display_name) || ' (' || username || ')' ELSE username END FROM app_users WHERE id=$u", ("$u", actor));
                var beforeLbl = oldDeduct ? "Trừ tồn kho" : "Không trừ tồn kho";
                var afterLbl = deductStock ? "Trừ tồn kho" : "Không trừ tồn kho";
                var qtyEffect = deductStock ? $"Đã xuất kho -{changedQty} SP" : $"Đã hoàn trả +{changedQty} SP về Kho";
                Run(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,'TOGGLE_ORDER_STOCK_MODE','V7_ORDER',$id,$d)",
                    ("$actor", actor > 0 ? actor : null), ("$id", id),
                    ("$d", $"[{actorLbl}] Chuyển chế độ kho đơn {orderCode}: {beforeLbl} → {afterLbl} ({qtyEffect})"));
            }

            return deductStock
                ? $"Đã chuyển đơn {orderCode} sang chế độ TRỪ TỒN KHO (Đã xuất -{changedQty} sản phẩm từ Kho) — Đã lưu Log."
                : $"Đã chuyển đơn {orderCode} sang chế độ KHÔNG TRỪ TỒN KHO (Đã hoàn trả +{changedQty} sản phẩm về Kho) — Đã lưu Log.";
        });

        DemoDb.NotifyDevicesChanged();
        return resultMsg;
    }

    public void UpdateCompletedOrderMain(
        long actor,
        long id,
        long customerId,
        string contactName,
        string customerPhone,
        string installAddress,
        string installAt,
        long durationMonths,
        string notes,
        bool cod,
        long? warehouseId,
        bool partner,
        string installer,
        long? installerEmployeeId,
        bool deductStock,
        bool noInstallFee,
        long? sellerRecordId = null,
        string? saleSource = null,
        string? activatedDate = null,
        IReadOnlyList<V7OrderLineEdit>? lineEdits = null,
        string? customExpiresDate = null,
        bool forceSyncDeviceExpiry = false,
        bool? recordSupplierDebt = null)
    {
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();
        Tx(actor, c => {
            GroupPriceResolver.EnsureRenewalSupplierSchema(c);
            var isMain = IsMainDeveloper(c, actor);
            if (!CanAdjustCompletedOrder(c, actor))
                throw new UnauthorizedAccessException("Tài khoản không có quyền điều chỉnh đơn hàng đã hoàn thành (chỉ Kế toán, Chủ sở hữu hoặc Vai trò được chỉ định).");

            var st = Status(c, id);
            if (st != "COMPLETED")
                throw new InvalidOperationException("Đơn hàng chưa hoàn thành, vui lòng dùng thao tác lưu thông thường.");

            if (!isMain && Scalar(c, "SELECT COUNT(*) FROM invoices WHERE v7_order_id=$id AND deleted_at IS NULL AND COALESCE(is_locked,0)=1", ("$id", id)) > 0)
                throw new InvalidOperationException("Đơn hàng đã có chứng từ kế toán chốt số / khóa sổ. Vui lòng mở khóa chứng từ bên Công nợ & Kế toán trước khi điều chỉnh.");

            if (partner && string.IsNullOrWhiteSpace(installer) && !(installerEmployeeId is > 0) && !(lineEdits?.Any(x => x.SupplierId is > 0) == true))
                throw new InvalidOperationException("Khi chọn nguồn 'Hãng / Nhà cung cấp lắp đặt', bắt buộc phải có tên Hãng / Nhà cung cấp.");

            long oldCustomerId, oldWarehouseId, oldOrderPrice, oldOrderCost, oldInstallerFee, oldDurationMonths;
            bool oldDeductStock, oldNoInstallFee, oldRecSupDebt;
            string oldSource, orderCode, existingActivatedAt;
            using (var oq = Cmd(c, @"SELECT customer_id, COALESCE(warehouse_id,0), source, COALESCE(deduct_stock,1), COALESCE(no_install_fee,0),
                COALESCE(code,''), COALESCE(activated_at,''), COALESCE(unit_price_vnd,0), COALESCE(installer_fee_vnd,0), COALESCE(duration_months,12),
                COALESCE(unit_cost_snapshot_vnd,0), COALESCE(record_supplier_debt,1)
                FROM v7_orders WHERE id=$id", ("$id", id)))
            using (var or = oq.ExecuteReader())
            {
                if (!or.Read()) throw new InvalidOperationException("Không tìm thấy đơn hàng.");
                oldCustomerId = or.GetInt64(0);
                oldWarehouseId = or.GetInt64(1);
                oldSource = or.GetString(2);
                oldDeductStock = or.GetInt64(3) == 1;
                oldNoInstallFee = or.GetInt64(4) == 1;
                orderCode = or.GetString(5);
                existingActivatedAt = or.GetString(6);
                oldOrderPrice = or.GetInt64(7);
                oldInstallerFee = or.GetInt64(8);
                oldDurationMonths = or.GetInt64(9);
                oldOrderCost = or.GetInt64(10);
                oldRecSupDebt = or.GetInt64(11) == 1;
            }
            var effRecSupDebt = recordSupplierDebt ?? oldRecSupDebt;

            var effCustomerId = customerId > 0 ? customerId : oldCustomerId;
            if (Scalar(c, "SELECT COUNT(*) FROM customers WHERE id=$id AND deleted_at IS NULL", ("$id", effCustomerId)) == 0)
                throw new InvalidOperationException("Khách hàng đã chọn không hợp lệ.");

            var defaultWh = Scalar(c, "SELECT COALESCE((SELECT id FROM warehouses WHERE deleted_at IS NULL ORDER BY id LIMIT 1), 1)");
            var effWarehouse = (warehouseId is > 0 && Scalar(c, "SELECT COUNT(*) FROM warehouses WHERE id=$w AND deleted_at IS NULL", ("$w", warehouseId.Value)) > 0)
                ? warehouseId.Value
                : (oldWarehouseId > 0 ? oldWarehouseId : defaultWh);

            var effDuration = durationMonths > 0 ? durationMonths : 12;
            string[] dateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy HH:mm:ss"];
            DateTime actDate = DateTime.Today;
            var rawAct = !string.IsNullOrWhiteSpace(activatedDate) ? activatedDate.Trim() : existingActivatedAt.Trim();
            if (!string.IsNullOrWhiteSpace(rawAct))
            {
                if (DateTime.TryParseExact(rawAct, dateFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedAct))
                    actDate = parsedAct.Date;
                else if (DateTime.TryParse(rawAct, System.Globalization.CultureInfo.GetCultureInfo("vi-VN"), System.Globalization.DateTimeStyles.None, out var parsedVi))
                    actDate = parsedVi.Date;
            }
            var actDateStr = actDate.ToString("yyyy-MM-dd");

            DateTime expDate = actDate.AddMonths((int)effDuration);
            if (!string.IsNullOrWhiteSpace(customExpiresDate))
            {
                var rawExp = customExpiresDate.Trim();
                if (DateTime.TryParseExact(rawExp, dateFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedExp))
                    expDate = parsedExp.Date;
                else if (DateTime.TryParse(rawExp, System.Globalization.CultureInfo.GetCultureInfo("vi-VN"), System.Globalization.DateTimeStyles.None, out var parsedExpVi))
                    expDate = parsedExpVi.Date;
            }
            if (expDate < actDate)
                throw new InvalidOperationException($"Ngày hết hạn thiết bị ({expDate:dd/MM/yyyy}) không được nhỏ hơn Ngày kích hoạt ({actDate:dd/MM/yyyy}).");
            var expDateStr = expDate.ToString("yyyy-MM-dd");

            long? empId = installerEmployeeId is > 0 ? installerEmployeeId : null;
            var installerName = (installer ?? "").Trim();
            if (empId.HasValue)
            {
                var empName = Str(c, "SELECT full_name FROM employees WHERE id=$id AND deleted_at IS NULL", ("$id", empId.Value));
                if (string.IsNullOrWhiteSpace(empName)) throw new InvalidOperationException("Nhân sự lắp đặt không tồn tại.");
                if (string.IsNullOrWhiteSpace(installerName)) installerName = empName;
            }
            else if (string.IsNullOrWhiteSpace(installerName))
            {
                if (partner && lineEdits is { Count: > 0 })
                {
                    var firstSup = lineEdits.Select(x => x.SupplierId).FirstOrDefault(s => s is > 0);
                    if (firstSup is > 0)
                        installerName = Str(c, "SELECT COALESCE(name,'') FROM suppliers WHERE id=$s", ("$s", firstSup.Value));
                }
                if (string.IsNullOrWhiteSpace(installerName))
                {
                    if (partner) throw new InvalidOperationException("Bắt buộc phải nhập tên Hãng lắp đặt.");
                    installerName = noInstallFee ? "Giao thiết bị (Không lắp đặt)" : "ĐV lắp đặt nội bộ";
                }
            }

            var (resolvedSellerId, resolvedSrc) = ResolveOrderSeller(c, effCustomerId, actor, sellerRecordId, saleSource);

            // 1 & 2. Đồng bộ chế độ tồn kho nếu chuyển đổi giữa Trừ kho <-> Không trừ kho
            if (oldDeductStock != deductStock)
            {
                ApplyCompletedOrderStockModeTransition(c, actor, id, oldDeductStock, deductStock, oldWarehouseId, effWarehouse, effCustomerId, orderCode);
            }

            // Đọc lại danh sách dòng với stock_unit_id & activation_id mới nhất của từng dòng
            var dbLines = new List<(long LineId, long ProductId, string ProductName, bool IsSerialized, long Qty, long OldUnitPrice, long UnitCost, string OldImei, string OldPlate, string OldVin, long StockUnitId, string ProductKind, long LineActId, long CurSupId, bool CurCustomCost)>();
            using (var lq2 = Cmd(c, @"SELECT l.id, l.product_id, p.name, p.is_serialized, l.quantity, l.unit_price_vnd, l.unit_cost_snapshot_vnd,
                COALESCE(l.imei,''), COALESCE(l.plate_no,''), COALESCE(l.vin_no,''), COALESCE(l.stock_unit_id,0), COALESCE(m.product_kind,'GOODS'), COALESCE(l.activation_id,0),
                COALESCE(l.supplier_id,0), COALESCE(l.is_custom_cost,0)
                FROM v7_order_lines l JOIN products p ON p.id=l.product_id
                LEFT JOIN product_catalog_metadata m ON m.product_id=p.id
                WHERE l.order_id=$o AND l.deleted_at IS NULL ORDER BY l.id", ("$o", id)))
            using (var lr2 = lq2.ExecuteReader())
            {
                while (lr2.Read())
                    dbLines.Add((lr2.GetInt64(0), lr2.GetInt64(1), lr2.GetString(2), lr2.GetInt64(3) == 1, lr2.GetInt64(4), lr2.GetInt64(5), lr2.GetInt64(6), lr2.GetString(7), lr2.GetString(8), lr2.GetString(9), lr2.GetInt64(10), lr2.GetString(11), lr2.GetInt64(12), lr2.GetInt64(13), lr2.GetInt64(14) == 1));
            }

            // 3. Tính toán & cập nhật Đơn giá bán + Công lắp + Giá vốn NCC (nếu Hãng đi lắp không trừ kho) từng dòng
            var editMap = (lineEdits ?? []).ToDictionary(x => x.LineId, x => x);
            long totalPrice = 0;
            long totalInstallerFee = 0;
            var updatedLinePricing = new List<(long ProductId, string ProductName, bool IsSerialized, long Qty, long UnitPrice, long InstallerFee, string Imei, string PlateNo)>();

            foreach (var ln in dbLines)
            {
                editMap.TryGetValue(ln.LineId, out var le);
                long newUnitPrice;
                if (le?.UnitPriceOverride is >= 0)
                {
                    newUnitPrice = le.UnitPriceOverride.Value;
                }
                else if (noInstallFee != oldNoInstallFee || effCustomerId != oldCustomerId)
                {
                    newUnitPrice = QuoteOrderPrice(c, effCustomerId, ln.ProductId, includeInstallPrice: !noInstallFee, durationMonths: noInstallFee ? 12 : effDuration).Price;
                }
                else
                {
                    newUnitPrice = ln.OldUnitPrice;
                }

                long newUnitFee = 0;
                if (!noInstallFee && empId.HasValue)
                {
                    using var rq = Cmd(c, "SELECT install_rate_vnd FROM v7_installer_product_rates WHERE employee_id=$e AND product_id=$p AND deleted_at IS NULL",
                        ("$e", empId.Value), ("$p", ln.ProductId));
                    var rateVal = rq.ExecuteScalar();
                    newUnitFee = rateVal is not null ? Convert.ToInt64(rateVal) : Scalar(c, "SELECT technical_fee_vnd FROM products WHERE id=$p", ("$p", ln.ProductId));
                }

                if (partner && !deductStock)
                {
                    var explicitSup = le?.SupplierId is not null
                        ? (le.SupplierId.Value > 0 ? le.SupplierId : null)
                        : (ln.CurSupId > 0 ? ln.CurSupId : (long?)null);
                    var sq = GroupPriceResolver.ResolvePartnerOrderSupplierAndCost(c, null, ln.ProductId, actDate, explicitSup, installerName);
                    var nextSupId = explicitSup is > 0 ? explicitSup.Value : (sq.SupplierId ?? 0);
                    long nextUnitCost;
                    bool nextIsCustomCost;
                    if (!effRecSupDebt)
                    {
                        nextUnitCost = 0;
                        nextIsCustomCost = false;
                    }
                    else if (le?.CustomCostVnd is >= 0)
                    {
                        nextUnitCost = le.CustomCostVnd.Value;
                        nextIsCustomCost = le.IsCustomCost ?? (nextUnitCost != sq.UnitCostVnd);
                    }
                    else if (ln.CurCustomCost)
                    {
                        nextUnitCost = ln.UnitCost;
                        nextIsCustomCost = true;
                    }
                    else
                    {
                        nextUnitCost = sq.UnitCostVnd;
                        nextIsCustomCost = false;
                    }
                    Run(c, "UPDATE v7_order_lines SET unit_price_vnd=$price, installer_fee_vnd=$fee, supplier_id=$sup, unit_cost_snapshot_vnd=$cost, is_custom_cost=$cust WHERE id=$lid",
                        ("$price", newUnitPrice), ("$fee", newUnitFee), ("$sup", nextSupId > 0 ? nextSupId : null), ("$cost", nextUnitCost), ("$cust", nextIsCustomCost ? 1 : 0), ("$lid", ln.LineId));
                }
                else if (!deductStock)
                {
                    Run(c, "UPDATE v7_order_lines SET unit_price_vnd=$price, installer_fee_vnd=$fee, supplier_id=NULL, unit_cost_snapshot_vnd=0, is_custom_cost=0 WHERE id=$lid",
                        ("$price", newUnitPrice), ("$fee", newUnitFee), ("$lid", ln.LineId));
                }
                else
                {
                    Run(c, "UPDATE v7_order_lines SET unit_price_vnd=$price, installer_fee_vnd=$fee, is_custom_cost=0 WHERE id=$lid",
                        ("$price", newUnitPrice), ("$fee", newUnitFee), ("$lid", ln.LineId));
                }

                var dispImei = (le?.Imei ?? ln.OldImei).Trim();
                var dispPlate = (le?.PlateNo ?? ln.OldPlate).Trim();
                totalPrice += newUnitPrice * ln.Qty;
                totalInstallerFee += newUnitFee * ln.Qty;
                updatedLinePricing.Add((ln.ProductId, ln.ProductName, ln.IsSerialized, ln.Qty, newUnitPrice, newUnitFee, dispImei, dispPlate));
            }

            // 4. Đồng bộ IMEI / Biển số / VIN / Thiết bị kích hoạt (activations & stock_units)
            var affectedActivationIds = new List<long>();
            if (lineEdits is { Count: > 0 })
            {
                var seenImeis = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var allImeis = new List<string>();
                var allPlates = new List<string>();
                var allVins = new List<string>();

                foreach (var ln in dbLines)
                {
                    if (!ln.IsSerialized) continue;
                    editMap.TryGetValue(ln.LineId, out var rep);
                    var cleanImei = (rep?.Imei ?? ln.OldImei).Trim();
                    var cleanPlate = (rep?.PlateNo ?? ln.OldPlate).Trim();
                    var cleanVin = (rep?.VinNo ?? ln.OldVin).Trim();

                    if (!string.IsNullOrWhiteSpace(cleanImei) && !seenImeis.Add(cleanImei))
                        throw new InvalidOperationException($"Mã IMEI '{cleanImei}' bị trùng lặp trong cùng đơn hàng.");

                    if (string.IsNullOrWhiteSpace(cleanImei))
                    {
                        Run(c, "UPDATE v7_order_lines SET plate_no=$plate, vin_no=$vin WHERE id=$lid",
                            ("$plate", cleanPlate), ("$vin", cleanVin), ("$lid", ln.LineId));
                        if (!string.IsNullOrWhiteSpace(cleanPlate)) allPlates.Add(cleanPlate);
                        if (!string.IsNullOrWhiteSpace(cleanVin)) allVins.Add(cleanVin);
                        continue;
                    }

                    long stockUnitId = ln.StockUnitId;
                    if (stockUnitId <= 0 && !string.IsNullOrWhiteSpace(ln.OldImei))
                    {
                        stockUnitId = Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE imei=$imei AND deleted_at IS NULL LIMIT 1), 0)", ("$imei", ln.OldImei));
                    }

                    var existingActId = ln.LineActId > 0
                        ? Scalar(c, "SELECT COALESCE((SELECT id FROM activations WHERE id=$aid AND deleted_at IS NULL LIMIT 1), 0)", ("$aid", ln.LineActId))
                        : 0;
                    if (existingActId <= 0 && stockUnitId > 0)
                        existingActId = Scalar(c, "SELECT COALESCE((SELECT id FROM activations WHERE stock_unit_id=$sid AND deleted_at IS NULL LIMIT 1), 0)", ("$sid", stockUnitId));
                    if (existingActId > 0 && stockUnitId <= 0)
                        stockUnitId = Scalar(c, "SELECT COALESCE((SELECT stock_unit_id FROM activations WHERE id=$aid LIMIT 1), 0)", ("$aid", existingActId));

                    if (existingActId > 0 && stockUnitId > 0)
                    {
                        if (!string.Equals(cleanImei, ln.OldImei, StringComparison.OrdinalIgnoreCase))
                        {
                            if (Scalar(c, "SELECT COUNT(*) FROM stock_units WHERE imei=$imei AND id<>$sid AND deleted_at IS NULL", ("$imei", cleanImei), ("$sid", stockUnitId)) > 0)
                                throw new InvalidOperationException($"IMEI '{cleanImei}' đã tồn tại trên thiết bị khác.");
                            Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE imei=$imei AND id<>$sid AND deleted_at IS NOT NULL", ("$imei", cleanImei), ("$sid", stockUnitId));
                            Run(c, "UPDATE stock_units SET imei=$imei, customer_id=CASE WHEN $chg=1 OR customer_id IS NULL OR customer_id=$oldC THEN $c ELSE customer_id END, updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                                ("$imei", cleanImei), ("$chg", effCustomerId != oldCustomerId ? 1 : 0), ("$oldC", oldCustomerId), ("$c", effCustomerId), ("$sid", stockUnitId));
                        }
                        else
                        {
                            Run(c, "UPDATE stock_units SET customer_id=CASE WHEN $chg=1 OR customer_id IS NULL OR customer_id=$oldC THEN $c ELSE customer_id END WHERE id=$sid",
                                ("$chg", effCustomerId != oldCustomerId ? 1 : 0), ("$oldC", oldCustomerId), ("$c", effCustomerId), ("$sid", stockUnitId));
                        }
                        Run(c, "UPDATE v7_order_lines SET imei=$imei, plate_no=$plate, vin_no=$vin, stock_unit_id=$sid, activation_id=$aid WHERE id=$lid",
                            ("$imei", cleanImei), ("$plate", cleanPlate), ("$vin", cleanVin), ("$sid", stockUnitId), ("$aid", existingActId), ("$lid", ln.LineId));
                        Run(c, @"UPDATE activations
                            SET customer_id=CASE WHEN $chg=1 OR customer_id=$oldC THEN $c ELSE customer_id END,
                                agency_name=CASE WHEN $chg=1 THEN (SELECT name FROM customers WHERE id=$c) ELSE agency_name END,
                                seller_id=CASE WHEN $chg=1 THEN $seller ELSE COALESCE($seller, seller_id) END,
                                plate_no=$plate, vin_no=$vin, activated_at=$act,
                                expires_at=CASE WHEN $forceExp=1 OR COALESCE(renewal_count,0)=0 THEN $exp ELSE expires_at END
                            WHERE id=$aid",
                            ("$chg", effCustomerId != oldCustomerId ? 1 : 0), ("$oldC", oldCustomerId), ("$c", effCustomerId),
                            ("$seller", resolvedSellerId), ("$plate", cleanPlate), ("$vin", cleanVin), ("$act", actDateStr),
                            ("$forceExp", forceSyncDeviceExpiry ? 1 : 0), ("$exp", expDateStr), ("$aid", existingActId));
                        affectedActivationIds.Add(existingActId);
                    }
                    else
                    {
                        ValidateImeiNotActiveOrPendingOnOtherOrder(c, cleanImei, id);

                        if (stockUnitId > 0)
                        {
                            var otherId = Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE UPPER(TRIM(imei))=UPPER($imei) AND id<>$sid AND deleted_at IS NULL LIMIT 1), 0)",
                                ("$imei", cleanImei), ("$sid", stockUnitId));
                            if (otherId > 0)
                            {
                                ReclaimAnonymouslyHeldStockUnitIfNeeded(c, otherId, effWarehouse, actor);
                                var otherStatus = Str(c, "SELECT status FROM stock_units WHERE id=$id", ("$id", otherId));
                                if (otherStatus is not ("IN_STOCK" or "CONSIGNED" or "TECHNICIAN"))
                                    throw new InvalidOperationException($"Mã IMEI '{cleanImei}' đang ở trạng thái '{otherStatus}' (không khả dụng trong kho).");
                                if (Scalar(c, "SELECT COUNT(*) FROM v7_stock_effects WHERE stock_unit_id=$oid AND order_id<>$o", ("$oid", otherId), ("$o", id)) > 0)
                                    DetachStockEffectToArchive(c, otherId, actor);
                                var otherProdId = Scalar(c, "SELECT COALESCE((SELECT product_id FROM stock_units WHERE id=$oid), $p)", ("$oid", otherId), ("$p", ln.ProductId));
                                ReleaseOrSwapExistingSlotIntoTargetUnit(c, stockUnitId, otherId, otherProdId, otherStatus, id, effCustomerId, effWarehouse, cleanImei, cleanPlate, cleanVin);
                                stockUnitId = otherId;
                            }
                            else
                            {
                                Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE UPPER(TRIM(imei))=UPPER($imei) AND id<>$sid AND deleted_at IS NOT NULL",
                                    ("$imei", cleanImei), ("$sid", stockUnitId));
                                Run(c, "UPDATE stock_units SET imei=$imei, status='INSTALLED', warehouse_id=NULL, customer_id=$c, updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                                    ("$imei", cleanImei), ("$c", effCustomerId), ("$sid", stockUnitId));
                            }
                        }
                        else if (deductStock)
                        {
                            var matchId = Scalar(c, "SELECT COALESCE((SELECT id FROM stock_units WHERE UPPER(TRIM(imei))=UPPER($imei) AND deleted_at IS NULL LIMIT 1), 0)", ("$imei", cleanImei));
                            if (matchId > 0)
                            {
                                ReclaimAnonymouslyHeldStockUnitIfNeeded(c, matchId, effWarehouse, actor);
                                stockUnitId = matchId;
                                Run(c, "UPDATE stock_units SET status='INSTALLED', warehouse_id=NULL, customer_id=$c, updated_at=CURRENT_TIMESTAMP WHERE id=$sid",
                                    ("$c", effCustomerId), ("$sid", stockUnitId));
                            }
                            else
                            {
                                Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE imei=$imei AND deleted_at IS NOT NULL", ("$imei", cleanImei));
                                Run(c, "INSERT INTO stock_units(product_id,imei,status,customer_id) VALUES($p,$imei,'INSTALLED',$c)",
                                    ("$p", ln.ProductId), ("$imei", cleanImei), ("$c", effCustomerId));
                                stockUnitId = Scalar(c, "SELECT last_insert_rowid()");
                            }
                        }
                        else
                        {
                            if (Scalar(c, "SELECT COUNT(*) FROM stock_units WHERE imei=$imei AND deleted_at IS NULL", ("$imei", cleanImei)) > 0)
                                throw new InvalidOperationException($"IMEI '{cleanImei}' đã tồn tại trong danh sách thiết bị.");
                            Run(c, "UPDATE stock_units SET imei = imei || '#DEL#' || id WHERE imei=$imei AND deleted_at IS NOT NULL", ("$imei", cleanImei));
                            Run(c, "INSERT INTO stock_units(product_id,imei,status,customer_id) VALUES($p,$imei,'INSTALLED',$c)",
                                ("$p", ln.ProductId), ("$imei", cleanImei), ("$c", effCustomerId));
                            stockUnitId = Scalar(c, "SELECT last_insert_rowid()");
                        }

                        var actProdId = Scalar(c, "SELECT COALESCE((SELECT product_id FROM stock_units WHERE id=$sid), $p)", ("$sid", stockUnitId), ("$p", ln.ProductId));
                        Run(c, @"INSERT INTO activations(v7_order_id,stock_unit_id,customer_id,product_id,seller_id,plate_no,vin_no,activated_at,expires_at)
                            VALUES($o,$s,$c,$p,$seller,$plate,$vin,$act,$exp)",
                            ("$o", id), ("$s", stockUnitId), ("$c", effCustomerId), ("$p", actProdId), ("$seller", resolvedSellerId), ("$plate", cleanPlate), ("$vin", cleanVin), ("$act", actDateStr), ("$exp", expDateStr));
                        var newActId = Scalar(c, "SELECT last_insert_rowid()");
                        Run(c, "UPDATE v7_order_lines SET imei=$imei, plate_no=$plate, vin_no=$vin, stock_unit_id=$sid, activation_id=$aid WHERE id=$lid",
                            ("$imei", cleanImei), ("$plate", cleanPlate), ("$vin", cleanVin), ("$sid", stockUnitId), ("$aid", newActId), ("$lid", ln.LineId));
                        affectedActivationIds.Add(newActId);
                    }

                    allImeis.Add(cleanImei);
                    if (!string.IsNullOrWhiteSpace(cleanPlate)) allPlates.Add(cleanPlate);
                    if (!string.IsNullOrWhiteSpace(cleanVin)) allVins.Add(cleanVin);
                }

                Run(c, "UPDATE v7_orders SET imei=$imei, plate_no=$plate, vin_no=$vin WHERE id=$id",
                    ("$imei", allImeis.Count > 0 ? string.Join(", ", allImeis) : "CHỜ-NHẬP-IMEI"),
                    ("$plate", string.Join(", ", allPlates.Distinct())),
                    ("$vin", string.Join(", ", allVins.Distinct())),
                    ("$id", id));
                SyncSupplementedChildOrderToParentConsignment(c, id);
            }
            else
            {
                using (var aq = Cmd(c, "SELECT id FROM activations WHERE v7_order_id=$o AND deleted_at IS NULL", ("$o", id)))
                using (var ar = aq.ExecuteReader())
                {
                    while (ar.Read()) affectedActivationIds.Add(ar.GetInt64(0));
                }
                Run(c, @"UPDATE activations
                    SET customer_id=CASE WHEN $chg=1 OR customer_id=$oldC THEN $c ELSE customer_id END,
                        agency_name=CASE WHEN $chg=1 THEN (SELECT name FROM customers WHERE id=$c) ELSE agency_name END,
                        seller_id=CASE WHEN $chg=1 THEN $seller ELSE COALESCE($seller, seller_id) END,
                        activated_at=$act,
                        expires_at=CASE WHEN $forceExp=1 OR COALESCE(renewal_count,0)=0 THEN $exp ELSE expires_at END
                    WHERE v7_order_id=$o AND deleted_at IS NULL",
                    ("$chg", effCustomerId != oldCustomerId ? 1 : 0), ("$oldC", oldCustomerId), ("$c", effCustomerId),
                    ("$seller", resolvedSellerId), ("$act", actDateStr), ("$forceExp", forceSyncDeviceExpiry ? 1 : 0), ("$exp", expDateStr), ("$o", id));
                Run(c, "UPDATE stock_units SET customer_id=CASE WHEN $chg=1 OR customer_id IS NULL OR customer_id=$oldC THEN $c ELSE customer_id END WHERE id IN (SELECT stock_unit_id FROM v7_order_lines WHERE order_id=$o AND stock_unit_id IS NOT NULL)",
                    ("$chg", effCustomerId != oldCustomerId ? 1 : 0), ("$oldC", oldCustomerId), ("$c", effCustomerId), ("$o", id));
            }

            Run(c, @"UPDATE inventory_transactions SET customer_id=$c
                WHERE movement_type='SALE_OUT'
                  AND id IN (SELECT l.transaction_id FROM inventory_transaction_lines l JOIN v7_stock_effects e ON e.stock_unit_id=l.stock_unit_id WHERE e.order_id=$o)",
                ("$c", effCustomerId), ("$o", id));

            // 5. Cập nhật bản ghi v7_orders chính
            var cleanContact = (contactName ?? "").Trim();
            var cleanPhone = (customerPhone ?? "").Trim();
            var cleanAddr = (installAddress ?? "").Trim();
            var cleanNotes = (notes ?? "").Trim();
            var finalOrderCost = Scalar(c, "SELECT COALESCE(SUM(quantity * unit_cost_snapshot_vnd), 0) FROM v7_order_lines WHERE order_id=$id AND deleted_at IS NULL", ("$id", id));
            Run(c, @"UPDATE v7_orders SET
                customer_id=$cust,
                seller_record_id=COALESCE($sellerRec, seller_record_id),
                sale_source=CASE WHEN $src<>'' THEN $src ELSE sale_source END,
                unit_price_vnd=$price,
                unit_cost_snapshot_vnd=$cost,
                source=$source,
                warehouse_id=$wh,
                installer=$inst,
                installer_employee_id=$emp,
                installer_fee_vnd=$fee,
                no_install_fee=$noInst,
                contact_name=$contact,
                customer_phone=$phone,
                duration_months=$dur,
                deduct_stock=$deduct,
                record_supplier_debt=$recSup,
                collect_on_delivery=$cod,
                install_address=$addr,
                install_at=$at,
                notes=$notes,
                activated_at=$act
                WHERE id=$id",
                ("$cust", effCustomerId),
                ("$sellerRec", resolvedSellerId),
                ("$src", resolvedSrc),
                ("$price", totalPrice),
                ("$cost", finalOrderCost),
                ("$source", partner ? "PARTNER" : "INTERNAL"),
                ("$wh", effWarehouse > 0 ? effWarehouse : null),
                ("$inst", installerName),
                ("$emp", empId),
                ("$fee", totalInstallerFee),
                ("$noInst", noInstallFee ? 1 : 0),
                ("$contact", cleanContact),
                ("$phone", cleanPhone),
                ("$dur", effDuration),
                ("$deduct", deductStock ? 1 : 0),
                ("$recSup", effRecSupDebt ? 1 : 0),
                ("$cod", cod ? 1 : 0),
                ("$addr", cleanAddr),
                ("$at", FormatInstallDateTime(installAt)),
                ("$notes", cleanNotes),
                ("$act", actDateStr),
                ("$id", id));

            // 6. Đồng bộ các luồng Kế toán / Công nợ phía sau (SALE, SERVICE, COMMISSION)
            var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            static void RecalcInvoiceAmountAndStatus(SqliteConnection conn, long invId, long newAmt, bool allowBelowSettled, string docLabel)
            {
                var paid = Scalar(conn, "SELECT COALESCE(SUM(allocated_vnd), 0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", invId));
                var offset = Scalar(conn, "SELECT COALESCE(offset_vnd, 0) FROM invoices WHERE id=$i", ("$i", invId));
                var settled = paid + offset;
                if (!allowBelowSettled && settled > 0 && newAmt < settled)
                    throw new InvalidOperationException($"{docLabel} đã thanh toán / đối trừ {settled:N0} ₫, không thể điều chỉnh giảm xuống {newAmt:N0} ₫ (thấp hơn số đã thanh toán). Vui lòng điều chỉnh phiếu thu/chi bên Kế toán trước.");
                var newStatus = newAmt <= 0 ? "PAID" : (settled <= 0 ? "OPEN" : (settled >= newAmt ? "PAID" : "PARTIAL"));
                Run(conn, "UPDATE invoices SET amount_vnd=$amt, status=$st WHERE id=$i", ("$amt", newAmt), ("$st", newStatus), ("$i", invId));
            }

            // 6A. Hóa đơn phải thu khách hàng (SALE)
            var saleInvId = Scalar(c, "SELECT COALESCE((SELECT id FROM invoices WHERE v7_order_id=$o AND invoice_type='SALE' AND deleted_at IS NULL AND status<>'VOID' ORDER BY id DESC LIMIT 1), 0)", ("$o", id));
            var baseInvNote = noInstallFee ? $"Đơn hàng {orderCode} (Không tính công lắp — Giá chưa lắp)" : $"Đơn hàng lắp đặt {orderCode}";
            var invNoteSegs = new List<string> { baseInvNote };
            var serLines = updatedLinePricing.Where(x => x.IsSerialized).ToList();
            if (serLines.Count > 0)
            {
                var vehSum = string.Join("; ", serLines.Select(v =>
                {
                    if (!string.IsNullOrWhiteSpace(v.Imei) && !string.IsNullOrWhiteSpace(v.PlateNo)) return $"IMEI: {v.Imei} · Biển số: {v.PlateNo}";
                    if (!string.IsNullOrWhiteSpace(v.Imei)) return $"IMEI: {v.Imei}";
                    if (!string.IsNullOrWhiteSpace(v.PlateNo)) return $"Chưa nhập IMEI · Biển số: {v.PlateNo}";
                    return "Chưa nhập IMEI";
                }));
                invNoteSegs.Add($"Thiết bị: {vehSum} (Hạn: {actDateStr} → {expDateStr})");
            }
            if (!string.IsNullOrWhiteSpace(cleanContact)) invNoteSegs.Add($"Chủ xe/KH: {cleanContact}");
            if (!string.IsNullOrWhiteSpace(cleanAddr)) invNoteSegs.Add($"Đ/c: {cleanAddr}");
            if (!string.IsNullOrWhiteSpace(resolvedSrc)) invNoteSegs.Add($"NV bán hàng: {resolvedSrc}");
            if (!string.IsNullOrWhiteSpace(cleanNotes)) invNoteSegs.Add($"Ghi chú: {cleanNotes}");
            var invNotes = string.Join(" · ", invNoteSegs);

            var lineDescPrefix = noInstallFee ? "Thiết bị (Không tính công lắp)" : "Thiết bị & lắp đặt";
            if (saleInvId > 0)
            {
                if (effCustomerId != oldCustomerId)
                {
                    var effCustName = Str(c, "SELECT COALESCE(name,'') FROM customers WHERE id=$c", ("$c", effCustomerId));
                    Run(c, @"UPDATE payments SET customer_id=$c, payee_name=$n
                        WHERE id IN (SELECT payment_id FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL)
                          AND deleted_at IS NULL",
                        ("$c", effCustomerId), ("$n", effCustName), ("$i", saleInvId));
                }
                Run(c, "UPDATE invoices SET customer_id=$c, notes=$notes WHERE id=$i", ("$c", effCustomerId), ("$notes", invNotes), ("$i", saleInvId));
                if (isMain)
                    Run(c, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", saleInvId));
                else
                    Run(c, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                        ("$now", nowIso), ("$actor", actor > 0 ? actor : null), ("$i", saleInvId));
                foreach (var grp in updatedLinePricing.GroupBy(x => (x.ProductId, x.ProductName, x.UnitPrice)))
                {
                    var grpVeh = grp.Where(x => x.IsSerialized).Select(v =>
                    {
                        if (!string.IsNullOrWhiteSpace(v.Imei) && !string.IsNullOrWhiteSpace(v.PlateNo)) return $"IMEI: {v.Imei} · BS: {v.PlateNo}";
                        if (!string.IsNullOrWhiteSpace(v.Imei)) return $"IMEI: {v.Imei}";
                        if (!string.IsNullOrWhiteSpace(v.PlateNo)) return $"Chưa nhập IMEI · BS: {v.PlateNo}";
                        return "";
                    }).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
                    var lineDesc = grpVeh.Count > 0
                        ? $"{lineDescPrefix}: {grp.Key.ProductName} — {string.Join("; ", grpVeh)}"
                        : $"{lineDescPrefix}: {grp.Key.ProductName}";
                    Run(c, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$desc,$p,$q,$price)",
                        ("$i", saleInvId), ("$desc", lineDesc), ("$p", grp.Key.ProductId), ("$q", grp.Sum(x => x.Qty)), ("$price", grp.Key.UnitPrice));
                }
                RecalcInvoiceAmountAndStatus(c, saleInvId, totalPrice, isMain, $"Hóa đơn bán hàng đơn {orderCode}");
            }
            else if (totalPrice > 0)
            {
                var invoiceNo = "HD-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                Run(c, @"INSERT INTO invoices(invoice_no,invoice_type,customer_id,v7_order_id,issued_at,due_at,amount_vnd,notes)
                    VALUES($no,'SALE',$c,$o,datetime('now','+7 hours'),date('now','+7 hours','+30 days'),$price,$notes)",
                    ("$no", invoiceNo), ("$c", effCustomerId), ("$o", id), ("$price", totalPrice), ("$notes", invNotes));
                var newInvId = Scalar(c, "SELECT last_insert_rowid()");
                foreach (var grp in updatedLinePricing.GroupBy(x => (x.ProductId, x.ProductName, x.UnitPrice)))
                {
                    var grpVeh = grp.Where(x => x.IsSerialized).Select(v =>
                    {
                        if (!string.IsNullOrWhiteSpace(v.Imei) && !string.IsNullOrWhiteSpace(v.PlateNo)) return $"IMEI: {v.Imei} · BS: {v.PlateNo}";
                        if (!string.IsNullOrWhiteSpace(v.Imei)) return $"IMEI: {v.Imei}";
                        if (!string.IsNullOrWhiteSpace(v.PlateNo)) return $"Chưa nhập IMEI · BS: {v.PlateNo}";
                        return "";
                    }).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
                    var lineDesc = grpVeh.Count > 0
                        ? $"{lineDescPrefix}: {grp.Key.ProductName} — {string.Join("; ", grpVeh)}"
                        : $"{lineDescPrefix}: {grp.Key.ProductName}";
                    Run(c, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$desc,$p,$q,$price)",
                        ("$i", newInvId), ("$desc", lineDesc), ("$p", grp.Key.ProductId), ("$q", grp.Sum(x => x.Qty)), ("$price", grp.Key.UnitPrice));
                }
            }

            // 6B. Chứng từ công nợ chi phí công lắp kỹ thuật (SERVICE)
            var srvInvId = Scalar(c, "SELECT COALESCE((SELECT id FROM invoices WHERE v7_order_id=$o AND invoice_type='SERVICE' AND deleted_at IS NULL AND status<>'VOID' ORDER BY id DESC LIMIT 1), 0)", ("$o", id));
            if (totalInstallerFee > 0)
            {
                var partnerLabel = !string.IsNullOrWhiteSpace(installerName) ? installerName : "Nhân sự lắp đặt";
                var srvNotes = $"{partnerLabel} — Công lắp đặt đơn {orderCode}";
                if (srvInvId > 0)
                {
                    Run(c, "UPDATE invoices SET notes=$notes WHERE id=$i", ("$notes", srvNotes), ("$i", srvInvId));
                    if (isMain)
                        Run(c, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", srvInvId));
                    else
                        Run(c, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                            ("$now", nowIso), ("$actor", actor > 0 ? actor : null), ("$i", srvInvId));
                    foreach (var grp in updatedLinePricing.Where(x => x.InstallerFee > 0).GroupBy(x => (x.ProductId, x.ProductName, x.InstallerFee)))
                    {
                        Run(c, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$desc,$p,$q,$price)",
                            ("$i", srvInvId), ("$desc", $"Công lắp đặt ({orderCode}): {grp.Key.ProductName}"), ("$p", grp.Key.ProductId), ("$q", grp.Sum(x => x.Qty)), ("$price", grp.Key.InstallerFee));
                    }
                    RecalcInvoiceAmountAndStatus(c, srvInvId, totalInstallerFee, isMain, $"Chứng từ công lắp đặt đơn {orderCode}");
                }
                else
                {
                    var srvNo = "CL-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
                    Run(c, @"INSERT INTO invoices(invoice_no,invoice_type,v7_order_id,issued_at,due_at,amount_vnd,notes)
                        VALUES($no,'SERVICE',$o,datetime('now','+7 hours'),date('now','+7 hours','+15 days'),$fee,$notes)",
                        ("$no", srvNo), ("$o", id), ("$fee", totalInstallerFee), ("$notes", srvNotes));
                    var newSrvId = Scalar(c, "SELECT last_insert_rowid()");
                    foreach (var grp in updatedLinePricing.Where(x => x.InstallerFee > 0).GroupBy(x => (x.ProductId, x.ProductName, x.InstallerFee)))
                    {
                        Run(c, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$desc,$p,$q,$price)",
                            ("$i", newSrvId), ("$desc", $"Công lắp đặt ({orderCode}): {grp.Key.ProductName}"), ("$p", grp.Key.ProductId), ("$q", grp.Sum(x => x.Qty)), ("$price", grp.Key.InstallerFee));
                    }
                }
            }
            else if (srvInvId > 0)
            {
                var srvSettled = Scalar(c, "SELECT COALESCE(SUM(allocated_vnd), 0) FROM payment_allocations WHERE invoice_id=$i AND deleted_at IS NULL", ("$i", srvInvId));
                if (!isMain && srvSettled > 0)
                    throw new InvalidOperationException($"Chứng từ công lắp kỹ thuật của đơn {orderCode} đã thanh toán {srvSettled:N0} ₫, không thể giảm công lắp về 0 ₫ trước khi hủy phân bổ bên Kế toán.");
                if (isMain)
                {
                    Run(c, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", srvInvId));
                    if (srvSettled <= 0)
                        Run(c, "DELETE FROM invoices WHERE id=$i", ("$i", srvInvId));
                    else
                        Run(c, "UPDATE invoices SET amount_vnd=0, status='VOID' WHERE id=$i", ("$i", srvInvId));
                }
                else
                {
                    Run(c, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                        ("$now", nowIso), ("$actor", actor > 0 ? actor : null), ("$i", srvInvId));
                    Run(c, "UPDATE invoices SET amount_vnd=0, status='VOID', deleted_at=$now, deleted_by=$actor WHERE id=$i",
                        ("$now", nowIso), ("$actor", actor > 0 ? actor : null), ("$i", srvInvId));
                }
            }

            // 6C. Đồng bộ Chứng từ Công nợ Phải trả NCC (LNCC-... · PURCHASE) cho đơn Hãng / NCC đi lắp không trừ kho
            GroupPriceResolver.SyncPartnerOrderSupplierInvoices(c, null, id, actor, isMain);
            var syncedFinalOrderCost = Scalar(c, "SELECT COALESCE(SUM(quantity * unit_cost_snapshot_vnd), 0) FROM v7_order_lines WHERE order_id=$id AND deleted_at IS NULL", ("$id", id));
            if (syncedFinalOrderCost != finalOrderCost)
            {
                finalOrderCost = syncedFinalOrderCost;
                Run(c, "UPDATE v7_orders SET unit_cost_snapshot_vnd=$cost WHERE id=$id", ("$cost", finalOrderCost), ("$id", id));
            }

            // 6D. Đồng bộ chứng từ Hoa hồng Seller (COMMISSION) đang mở
            SyncOpenSellerCommissions(c);

            Event(c, id, actor, isMain ? "MAIN_EDITED_COMPLETED" : "ADJUSTED_COMPLETED_ORDER");
            if (!isMain)
            {
                var actorLbl = Str(c, "SELECT CASE WHEN COALESCE(TRIM(display_name),'')<>'' THEN TRIM(display_name) || ' (' || username || ')' ELSE username END FROM app_users WHERE id=$u", ("$u", actor));
                if (string.IsNullOrWhiteSpace(actorLbl)) actorLbl = $"User#{actor}";
                var diffs = new List<string>();
                if (oldOrderPrice != totalPrice)
                    diffs.Add($"Tổng tiền đơn: {oldOrderPrice:N0} ₫ → {totalPrice:N0} ₫");
                if ((partner && !deductStock) && (oldOrderCost != finalOrderCost || oldRecSupDebt != effRecSupDebt))
                    diffs.Add($"Công nợ NCC: {(oldRecSupDebt ? $"{oldOrderCost:N0} ₫" : "Tắt")} → {(effRecSupDebt ? $"{finalOrderCost:N0} ₫" : "Tắt")}");
                if (oldInstallerFee != totalInstallerFee)
                    diffs.Add($"Công lắp: {oldInstallerFee:N0} ₫ → {totalInstallerFee:N0} ₫");
                if (effCustomerId != oldCustomerId)
                {
                    var oldCustLbl = Str(c, "SELECT COALESCE(name,'') FROM customers WHERE id=$c", ("$c", oldCustomerId));
                    var newCustLbl = Str(c, "SELECT COALESCE(name,'') FROM customers WHERE id=$c", ("$c", effCustomerId));
                    diffs.Add($"Khách hàng: [{oldCustLbl}] → [{newCustLbl}]");
                }
                if (!string.Equals(existingActivatedAt.Trim(), actDateStr, StringComparison.OrdinalIgnoreCase) || oldDurationMonths != effDuration || forceSyncDeviceExpiry)
                    diffs.Add($"Hạn thiết bị: {actDateStr} → {expDateStr} ({effDuration}T)");
                var diffSummary = diffs.Count > 0 ? string.Join(" · ", diffs) : $"Đồng bộ đơn {orderCode} (Tổng: {totalPrice:N0} ₫ · Hạn: {actDateStr} → {expDateStr})";
                var fullLog = $"[{actorLbl}] Điều chỉnh đơn hoàn thành {orderCode}: {diffSummary}";
                Run(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,'ADJUST_COMPLETED_ORDER','V7_ORDER',$id,$d)",
                    ("$actor", actor > 0 ? actor : null), ("$id", id), ("$d", fullLog));
                foreach (var aid in affectedActivationIds.Distinct())
                {
                    Run(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($actor,'ADJUST_COMPLETED_ORDER','ACTIVATION',$aid,$d)",
                        ("$actor", actor > 0 ? actor : null), ("$aid", aid), ("$d", fullLog));
                }
            }
            return 0;
        });

        DemoDb.NotifyDevicesChanged();
    }
}
