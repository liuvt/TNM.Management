using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace TNM.Management.Services;

/// <summary>
/// Danh mục đầu vào V7. Các luồng PO, SO, gia hạn chỉ đọc ID và gọi hàm tra giá;
/// không ghi đè danh mục hay tạo bảng giá riêng tại luồng giao dịch.
/// SQLite writer được serialize bằng BEGIN IMMEDIATE để cấp SKU không trùng.
/// </summary>
public sealed class InputCatalog(IWebHostEnvironment env)
{
    private readonly string dbPath = Path.Combine(env.ContentRootPath, "App_Data", "tnm-local.db");
    public record Choice(long Id, string Code, string Name, long? ParentId = null, string ParentName = "")
    {
        public string HierarchyLabel => ParentId is > 0 && !string.IsNullOrWhiteSpace(ParentName)
            ? $"↳ [Nhóm con] {ParentName} › {Name}"
            : Name;
    }
    public record SupplierGroup(long Id, string Code, string Name, long Suppliers);
    public record Supplier(
        long Id,
        string Code,
        string Name,
        long? GroupId,
        string Group,
        string Phone,
        string TaxCode,
        string Address = "",
        string BankName = "",
        string BankAccountHolder = "",
        string BankAccountNumber = "");
    public record Area(long Id, string Code, string Name, long Warehouses);
    public record Warehouse(
        long Id,
        string Code,
        string Name,
        long? AreaId,
        string Area,
        string Address,
        long ImeiCount = 0,
        long InStockCount = 0,
        long InstalledCount = 0,
        long ConsignedOrTechCount = 0,
        long QtyStockCount = 0);
    public record WarehouseImeiItem(
        long StockUnitId,
        string Imei,
        long ProductId,
        string ProductSku,
        string ProductName,
        string Status,
        string Holder,
        string PlateNo,
        string OrderCode,
        string UpdatedAt,
        string ExpiresAt,
        string Notes);
    public record WarehouseQuantityItem(
        long ProductId,
        string ProductSku,
        string ProductName,
        string Unit,
        bool IsSerialized,
        string LocationCode,
        string LocationName,
        long Quantity);
    public record Product(long Id, string Code, string Name, long GroupId, string Group, bool Active);
    public record Customer(
        long Id,
        string Code,
        string Name,
        long? GroupId,
        string Group,
        string Phone,
        string Address,
        string SourceName = "",
        string RepresentativeName = "",
        long? SellerId = null,
        long? SubGroupId = null,
        string SubGroupName = "",
        long DeviceCount = 0,
        long CompletedOrderCount = 0)
    {
        public string B2BDisplayName => string.IsNullOrWhiteSpace(RepresentativeName) ? Name : $"{Name} (ĐD: {RepresentativeName})";
        public string FullGroupDisplay => string.IsNullOrWhiteSpace(SubGroupName) ? Group : $"{Group} › {SubGroupName}";
    }
    public record Seller(
        long Id,
        string Code,
        string Name,
        string Phone,
        string Department,
        long OrderCommissionVnd,
        long RenewalCommissionVnd,
        string Notes,
        long CustomerCount = 0,
        long TotalOrders = 0,
        long CompletedOrders = 0,
        long CompletedDevices = 0,
        long SalesRevenueVnd = 0,
        long RenewalCount = 0,
        long RenewalRevenueVnd = 0)
    {
        public long EstimatedCommissionVnd => (CompletedDevices * OrderCommissionVnd) + (RenewalCount * RenewalCommissionVnd);
    }
    public record SellerPeriodOption(string Ym, string Label, long CompletedOrders, long CompletedDevices, long SalesRevenueVnd, long RenewalCount, long RenewalRevenueVnd);
    public record SellerActivityLogItem(
        string Kind,
        long RecordId,
        string Code,
        string Status,
        string OccurredAt,
        string PeriodYm,
        string CustomerName,
        string ContactOrPlate,
        string ProductSummary,
        long DeviceQty,
        long RevenueVnd,
        long EstimatedCommissionVnd);

    public record InstallerRateChip(long ProductId, string Sku, string ProductName, long Rate);
    public record Installer(
        long Id,
        string Code,
        string Name,
        string Department,
        string Phone,
        string RateSummary,
        List<InstallerRateChip>? RateChips = null,
        long TotalOrders = 0,
        long CompletedOrders = 0,
        long CompletedDevices = 0,
        long OpenOrders = 0,
        long OpenDevices = 0,
        long TotalInstallerFeeVnd = 0,
        string LastInstalledAt = "",
        long PaidAmountVnd = 0,
        long DisbursementCount = 0,
        string LastPaidAt = "")
    {
        public long RemainingFeeVnd => TotalInstallerFeeVnd - PaidAmountVnd;
    }

    public record InstallerDisbursementItem(
        long PaymentId,
        string PaymentNo,
        string Direction,
        string PaidAt,
        string Method,
        long AmountVnd,
        string CategoryCode,
        string CategoryName,
        string PayeeName,
        string ReferenceDoc,
        string LinkedOrderCodes,
        string LinkedInvoiceNos,
        string Notes,
        string CreatedByDisplay,
        bool IsLocked)
    {
        public long SignedOutAmountVnd => string.Equals(Direction, "IN", StringComparison.OrdinalIgnoreCase) ? -AmountVnd : AmountVnd;

        public string DirectionDisplay => string.Equals(Direction, "IN", StringComparison.OrdinalIgnoreCase)
            ? "Thu hoàn ứng (−)"
            : "Phiếu chi Kế toán";

        public string MethodDisplay => Method switch
        {
            "CASH" => "Tiền mặt",
            "BANK" => "Ngân hàng",
            "OFFSET" => "Cấn trừ trực tiếp",
            "SETTLE" => "Chốt tất toán = 0",
            _ => Method
        };

        public string DisplayPaidAt => VnDateTimeHelper.FormatDisplay(PaidAt, false);

        public string PeriodYm
        {
            get
            {
                var raw = (PaidAt ?? "").Trim();
                if (raw.Length >= 7 && raw[4] == '-') return raw[..7];
                if (ExcelExporter.TryParseDeviceDate(raw, out var dt)) return dt.ToString("yyyy-MM");
                return "";
            }
        }
    }

    public record InstallerWorkLogItem(
        long OrderId,
        string OrderCode,
        string OrderKind,
        string OrderStatus,
        string InstallAt,
        string ActivatedAt,
        string CompletedAt,
        string CreatedAt,
        string CustomerCode,
        string CustomerName,
        string ContactName,
        string InstallAddress,
        long ProductId,
        string ProductSku,
        string ProductName,
        long Quantity,
        string Imei,
        string PlateNo,
        string VinNo,
        long InstallerFeeVnd,
        string OrderNotes)
    {
        public bool IsPendingImei =>
            string.IsNullOrWhiteSpace(Imei) || string.Equals(Imei.Trim(), "CHỜ-NHẬP-IMEI", StringComparison.OrdinalIgnoreCase);

        public string DisplayImei => IsPendingImei ? "" : Imei.Trim();

        public string DisplayTime =>
            !string.IsNullOrWhiteSpace(InstallAt) ? InstallAt.Trim()
            : !string.IsNullOrWhiteSpace(ActivatedAt) ? ExcelExporter.FormatDateDdMmYyyy(ActivatedAt)
            : !string.IsNullOrWhiteSpace(CompletedAt) ? VnDateTimeHelper.FormatDisplay(CompletedAt)
            : VnDateTimeHelper.FormatDisplay(CreatedAt);

        public string CompletedOrActivatedDisplay =>
            !string.IsNullOrWhiteSpace(ActivatedAt) ? ExcelExporter.FormatDateDdMmYyyy(ActivatedAt)
            : !string.IsNullOrWhiteSpace(CompletedAt) ? VnDateTimeHelper.FormatDisplay(CompletedAt)
            : "—";

        public string PeriodYm
        {
            get
            {
                if (ExcelExporter.TryParseDeviceDate(ActivatedAt, out var actDt))
                    return actDt.ToString("yyyy-MM");
                if (ExcelExporter.TryParseDeviceDate(CompletedAt, out var cmpDt))
                    return cmpDt.ToString("yyyy-MM");
                if (ExcelExporter.TryParseDeviceDate(CreatedAt, out var crtDt))
                    return crtDt.ToString("yyyy-MM");
                return "";
            }
        }

        public string StatusDisplay => VnLabels.OrderStatus(OrderStatus);
    }
    public record InstallerRate(long Id, long EmployeeId, string EmployeeCode, string EmployeeName, long ProductId, string Product, long InstallRate, string EffectiveFrom);
    public record PurchasePrice(long Id, long GroupId, string Group, long ProductId, string Product, long UnitCost, string EffectiveFrom, long RenewalCost = 0);
    public record SalePrice(long Id, long GroupId, string Group, long ProductId, string Product, long Standard, long Installed, long Renewal, string EffectiveFrom);
    public record Campaign(long Id, long GroupId, string Group, string Name, int Discount, string From, string To, bool Active, string Description = "");
    public record PriceQuote(long GroupId, long ProductId, string ProductSku, long BasePrice, long FinalPrice, int DiscountPercent, long? CampaignId, string? CampaignName, string EffectiveDate);

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, ForeignKeys = true, Pooling = true, DefaultTimeout = 15 }.ToString());
        c.Open(); AuditRuntime.Attach(c);
        using var cmd = c.CreateCommand(); cmd.CommandText = "PRAGMA busy_timeout=15000"; cmd.ExecuteNonQuery();
        return c;
    }
    private static SqliteCommand Cmd(SqliteConnection c, string sql, params (string, object?)[] p) { var cmd = c.CreateCommand(); cmd.CommandText = sql; foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value); return cmd; }
    private static void Do(SqliteConnection c, string sql, params (string, object?)[] p) { using var cmd = Cmd(c, sql, p); cmd.ExecuteNonQuery(); }
    private static long Num(SqliteConnection c, string sql, params (string, object?)[] p) { using var cmd = Cmd(c, sql, p); var v = cmd.ExecuteScalar(); return v is null or DBNull ? 0L : Convert.ToInt64(v); }
    private static object? Cell(SqliteConnection c, string sql, params (string, object?)[] p) { using var cmd = Cmd(c, sql, p); var v = cmd.ExecuteScalar(); return v is DBNull ? null : v; }
    private static string Txt(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetString(i);
    private static long? Opt(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
    private static List<T> Read<T>(SqliteConnection c, string sql, Func<SqliteDataReader, T> map, params (string, object?)[] p) { using var cmd = Cmd(c, sql, p); using var r = cmd.ExecuteReader(); var list = new List<T>(); while (r.Read()) list.Add(map(r)); return list; }
    private T Write<T>(long actor, Func<SqliteConnection, T> action) { using var scope = AuditRuntime.As(actor); return Write(action); }
    private T Write<T>(Func<SqliteConnection, T> action) { using var c = Open(); Do(c, "BEGIN IMMEDIATE"); try { var result = action(c); Do(c, "COMMIT"); return result; } catch { Do(c, "ROLLBACK"); throw; } }
    private static string Required(string text, string label, int max = 160) { text = (text ?? "").Trim(); if (text.Length == 0 || text.Length > max) throw new InvalidOperationException($"{label}: bắt buộc, tối đa {max} ký tự."); return text; }
    private static string Code(string value) { value = Required(value, "Mã", 32).ToUpperInvariant(); if (!Regex.IsMatch(value, @"^[A-Z0-9_-]+$")) throw new InvalidOperationException("Mã chỉ gồm A–Z, 0–9, dấu _ và -."); return value; }
    private static void Exists(SqliteConnection c, string table, long id) { if (id <= 0 || table is not ("supplier_groups" or "product_groups" or "customer_groups" or "warehouse_areas" or "suppliers" or "products" or "customers" or "warehouses" or "employees" or "v7_sellers")) throw new InvalidOperationException("Danh mục không hợp lệ."); if (Num(c, $"SELECT COUNT(*) FROM {table} WHERE id=$id AND deleted_at IS NULL", ("$id", id)) == 0) throw new InvalidOperationException("Mục đã chọn không tồn tại."); }
    private static bool IsMainDeveloper(SqliteConnection c, long actor) =>
        actor > 0 && Num(c, "SELECT COUNT(*) FROM app_users WHERE id=$u AND LOWER(username)='vanlt_it'", ("$u", actor)) > 0;
    private static void Audit(SqliteConnection c, long actor, string operation, string entity, long id, string detail)
    {
        if (IsMainDeveloper(c, actor)) return;
        Do(c, "INSERT INTO audit_logs(actor_user_id,action,entity,entity_id,details) VALUES($a,$op,$e,$id,$d)", ("$a", actor), ("$op", operation), ("$e", entity), ("$id", id), ("$d", detail));
    }

    public void Initialize()
    {
        Write(c => {
            Do(c, """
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

            var cgCols = Read(c, "PRAGMA table_info(customer_groups)", r => Txt(r, 1));
            if (!cgCols.Any(x => string.Equals(x, "parent_id", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE customer_groups ADD COLUMN parent_id INTEGER REFERENCES customer_groups(id)");

            var supCols = Read(c, "PRAGMA table_info(suppliers)", r => Txt(r, 1));
            if (!supCols.Any(x => string.Equals(x, "address", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE suppliers ADD COLUMN address TEXT NOT NULL DEFAULT ''");
            if (!supCols.Any(x => string.Equals(x, "bank_name", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE suppliers ADD COLUMN bank_name TEXT NOT NULL DEFAULT ''");
            if (!supCols.Any(x => string.Equals(x, "bank_account_holder", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE suppliers ADD COLUMN bank_account_holder TEXT NOT NULL DEFAULT ''");
            if (!supCols.Any(x => string.Equals(x, "bank_account_number", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE suppliers ADD COLUMN bank_account_number TEXT NOT NULL DEFAULT ''");

            // Khởi tạo sẵn các nhóm con mẫu cho Đại lý / HTX (AGENCY / DEALER / COOP) nếu nhóm đó chưa có nhóm con nào
            var cgDelCond = cgCols.Any(x => string.Equals(x, "deleted_at", StringComparison.OrdinalIgnoreCase)) ? "AND deleted_at IS NULL" : "";
            var agencyRoots = Read(c, $@"
                SELECT id, code, name FROM customer_groups
                WHERE parent_id IS NULL {cgDelCond}
                  AND (code IN ('AGENCY', 'DEALER', 'COOP', 'CORP') OR name LIKE '%Đại lý%' OR name LIKE '%HTX%' OR name LIKE '%Hợp tác xã%')",
                r => (Id: r.GetInt64(0), Code: Txt(r, 1), Name: Txt(r, 2)));
            foreach (var rg in agencyRoots)
            {
                if (Num(c, "SELECT COUNT(*) FROM customer_groups WHERE parent_id=$p", ("$p", rg.Id)) == 0)
                {
                    var pfx = rg.Code switch
                    {
                        "AGENCY" or "DEALER" => "DL-NHOM",
                        "COOP" => "HTX-NHOM",
                        "CORP" => "DN-NHOM",
                        _ => $"{rg.Code}-NHOM"
                    };
                    Do(c, @"INSERT OR IGNORE INTO customer_groups(code, name, parent_id) VALUES
                        ($c1, $n1, $p),
                        ($c2, $n2, $p),
                        ($c3, $n3, $p)",
                        ("$c1", $"{pfx}-1"), ("$n1", $"{rg.Name} — Nhóm giá 1"),
                        ("$c2", $"{pfx}-2"), ("$n2", $"{rg.Name} — Nhóm giá 2"),
                        ("$c3", $"{pfx}-3"), ("$n3", $"{rg.Name} — Nhóm giá 3"),
                        ("$p", rg.Id));
                }
            }

            var custCols = Read(c, "PRAGMA table_info(customers)", r => Txt(r, 1));
            if (!custCols.Any(x => string.Equals(x, "representative_name", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE customers ADD COLUMN representative_name TEXT NOT NULL DEFAULT ''");
            if (!custCols.Any(x => string.Equals(x, "seller_id", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE customers ADD COLUMN seller_id INTEGER REFERENCES v7_sellers(id)");
            if (!custCols.Any(x => string.Equals(x, "sub_group_id", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE customers ADD COLUMN sub_group_id INTEGER REFERENCES customer_groups(id)");

            var orderCols = Read(c, "PRAGMA table_info(v7_orders)", r => Txt(r, 1));
            if (!orderCols.Any(x => string.Equals(x, "seller_record_id", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE v7_orders ADD COLUMN seller_record_id INTEGER REFERENCES v7_sellers(id)");
            if (!orderCols.Any(x => string.Equals(x, "record_supplier_debt", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE v7_orders ADD COLUMN record_supplier_debt INTEGER NOT NULL DEFAULT 1");

            var orderLineCols = Read(c, "PRAGMA table_info(v7_order_lines)", r => Txt(r, 1));
            if (!orderLineCols.Any(x => string.Equals(x, "supplier_id", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE v7_order_lines ADD COLUMN supplier_id INTEGER REFERENCES suppliers(id)");

            var supPriceCols = Read(c, "PRAGMA table_info(v7_supplier_group_prices)", r => Txt(r, 1));
            if (!supPriceCols.Any(x => string.Equals(x, "renewal_cost_vnd", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE v7_supplier_group_prices ADD COLUMN renewal_cost_vnd INTEGER NOT NULL DEFAULT 0");

            var renCols = Read(c, "PRAGMA table_info(renewals)", r => Txt(r, 1));
            if (!renCols.Any(x => string.Equals(x, "seller_id", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE renewals ADD COLUMN seller_id INTEGER REFERENCES v7_sellers(id)");
            if (!renCols.Any(x => string.Equals(x, "seller_name", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE renewals ADD COLUMN seller_name TEXT NOT NULL DEFAULT ''");
            if (!renCols.Any(x => string.Equals(x, "renewal_supplier_id", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE renewals ADD COLUMN renewal_supplier_id INTEGER REFERENCES suppliers(id)");
            if (!renCols.Any(x => string.Equals(x, "renewal_cost_vnd", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE renewals ADD COLUMN renewal_cost_vnd INTEGER NOT NULL DEFAULT 0");
            if (!renCols.Any(x => string.Equals(x, "record_supplier_debt", StringComparison.OrdinalIgnoreCase)))
                Do(c, "ALTER TABLE renewals ADD COLUMN record_supplier_debt INTEGER NOT NULL DEFAULT 1");

            // Khởi tạo tự động Giá gia hạn trả NCC (12T) trên dòng thiết bị chính từ các mã dịch vụ gia hạn cũ (nếu chưa khai báo)
            // Lưu ý: NCC Nasa (DX00002 / SP000019 / DX00026) hiện chưa có số trên mã dịch vụ nên giữ nguyên 0 để nhân sự nhập tay
            var supDelCond = supPriceCols.Any(x => string.Equals(x, "deleted_at", StringComparison.OrdinalIgnoreCase)) ? "AND gp2.deleted_at IS NULL" : "";
            var seedPairs = new (string MainSku, string ServiceSku)[]
            {
                ("SP000001", "DX00025"),
                ("SP000005", "DX00020"),
                ("SP000006", "DX00021"),
                ("SP000012", "DX00018"),
                ("CAM4CH", "DX00018"),
                ("SP000019", "DX00022"),
                ("DX00002", "DX00022"),
                ("DX00026", "DX00022")
            };
            foreach (var (mainSku, srvSku) in seedPairs)
            {
                Do(c, $@"
                    UPDATE v7_supplier_group_prices
                    SET renewal_cost_vnd = COALESCE((
                        SELECT MAX(gp2.unit_cost_vnd)
                        FROM v7_supplier_group_prices gp2
                        JOIN products p2 ON p2.id = gp2.product_id
                        WHERE gp2.supplier_group_id = v7_supplier_group_prices.supplier_group_id
                          AND UPPER(p2.sku) = $srvSku
                          AND gp2.unit_cost_vnd > 0
                          {supDelCond}
                    ), 0)
                    WHERE COALESCE(renewal_cost_vnd, 0) = 0
                      AND product_id IN (SELECT id FROM products WHERE UPPER(sku) = $mainSku)",
                    ("$mainSku", mainSku), ("$srvSku", srvSku));
            }

            if (Num(c, "SELECT COUNT(*) FROM v7_sellers") == 0)
            {
                Do(c, """
                    INSERT INTO v7_sellers(code, full_name, phone, department, order_commission_vnd, renewal_commission_vnd, notes)
                    VALUES
                      ('SL001', 'Nguyễn Minh Anh', '0909112233', 'Sale Nội bộ (Kinh doanh)', 100000, 50000, 'Nhân viên kinh doanh khu vực Miền Nam'),
                      ('SL002', 'Lê Hoàng Nam', '0909223344', 'Sale Đại lý / HTX (B2B)', 100000, 50000, 'Phụ trách khối HTX & Đại lý vận tải'),
                      ('SL003', 'Trần Thu Hà', '0909334455', 'Sale Nội bộ & Gia hạn', 100000, 50000, 'Chuyên trách bán mới & chăm sóc gia hạn'),
                      ('SL004', 'Phạm Quốc Tuấn', '0909445566', 'Cộng tác viên Sale (CTV)', 80000, 40000, 'Cộng tác viên phát triển thị trường');
                    """);
            }

            // Đồng bộ khách hàng, đơn hàng và gia hạn cũ chưa gắn seller_id
            Do(c, @"UPDATE customers SET seller_id = COALESCE(
                (SELECT s.id FROM v7_sellers s WHERE customers.source_name LIKE '%' || s.full_name || '%' OR customers.source_name LIKE '%' || s.code || '%' LIMIT 1),
                (SELECT s.id FROM v7_sellers s ORDER BY s.id ASC LIMIT 1))
                WHERE seller_id IS NULL");
            Do(c, @"UPDATE customers SET source_name = (SELECT s.code || ' — ' || s.full_name FROM v7_sellers s WHERE s.id = customers.seller_id)
                WHERE seller_id IS NOT NULL AND (source_name IS NULL OR source_name = '')");
            Do(c, @"UPDATE v7_orders SET seller_record_id = COALESCE(
                (SELECT s.id FROM v7_sellers s WHERE v7_orders.sale_source LIKE '%' || s.full_name || '%' OR v7_orders.sale_source LIKE '%' || s.code || '%' LIMIT 1),
                (SELECT c.seller_id FROM customers c WHERE c.id = v7_orders.customer_id),
                (SELECT s.id FROM v7_sellers s ORDER BY s.id ASC LIMIT 1))
                WHERE seller_record_id IS NULL AND status <> 'COMPLETED'");
            Do(c, @"UPDATE renewals SET
                seller_id = COALESCE(
                    (SELECT o.seller_record_id FROM activations a JOIN v7_orders o ON o.id = a.v7_order_id WHERE a.id = renewals.activation_id),
                    (SELECT c.seller_id FROM activations a JOIN customers c ON c.id = a.customer_id WHERE a.id = renewals.activation_id),
                    (SELECT s.id FROM v7_sellers s ORDER BY s.id ASC LIMIT 1))
                WHERE seller_id IS NULL");
            Do(c, @"UPDATE renewals SET seller_name = COALESCE(
                (SELECT s.code || ' — ' || s.full_name FROM v7_sellers s WHERE s.id = renewals.seller_id), '')
                WHERE (seller_name IS NULL OR seller_name = '') AND seller_id IS NOT NULL");

            Do(c, """
                CREATE TABLE IF NOT EXISTS v7_installer_product_rates(
                  id INTEGER PRIMARY KEY,
                  employee_id INTEGER NOT NULL REFERENCES employees(id),
                  product_id INTEGER NOT NULL REFERENCES products(id),
                  install_rate_vnd INTEGER NOT NULL DEFAULT 0 CHECK(install_rate_vnd>=0),
                  effective_from TEXT NOT NULL DEFAULT (date('now')),
                  UNIQUE(employee_id, product_id)
                );
                CREATE INDEX IF NOT EXISTS ix_installer_rates ON v7_installer_product_rates(employee_id, product_id);
                """);
            var codes = Read(c, "SELECT sku FROM products WHERE sku GLOB 'DX[0-9]*'", r => Txt(r, 0));
            var max = codes.Where(x => x.Length >= 7 && x.StartsWith("DX", StringComparison.Ordinal) && x[2..].All(char.IsDigit))
                .Select(x => long.TryParse(x[2..], out var n) ? n : 0).DefaultIfEmpty(0).Max();
            Do(c, "INSERT OR IGNORE INTO v7_sku_sequences(prefix,last_number) VALUES('DX',0)");
            Do(c, "UPDATE v7_sku_sequences SET last_number=MAX(last_number,$max) WHERE prefix='DX'", ("$max", max));

            var maxCust = GetMaxExistingCustomerNumber(c);
            Do(c, "INSERT OR IGNORE INTO v7_sku_sequences(prefix,last_number) VALUES('KH',9)");
            Do(c, "UPDATE v7_sku_sequences SET last_number=MAX(last_number,$max) WHERE prefix='KH'", ("$max", maxCust));
            return 0;
        });
    }

    private static long GetMaxExistingCustomerNumber(SqliteConnection c, SqliteTransaction? tx = null)
    {
        static long ScalarLong(SqliteConnection conn, SqliteTransaction? tran, string sql)
        {
            using var cmd = conn.CreateCommand(); cmd.Transaction = tran;
            cmd.CommandText = sql; return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
        }
        var maxId = ScalarLong(c, tx, "SELECT COALESCE(MAX(id),0) FROM customers");
        var countAll = ScalarLong(c, tx, "SELECT COUNT(*) FROM customers");
        long maxFromCode = 0;
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT code FROM customers";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var code = r.IsDBNull(0) ? "" : r.GetString(0);
                var m = Regex.Match(code, @"(\d+)$");
                if (m.Success && long.TryParse(m.Groups[1].Value, out var parsed) && parsed > maxFromCode)
                {
                    maxFromCode = parsed;
                }
            }
        }
        // Mặc định bắt đầu từ 10 (last_number tối thiểu = 9) theo dữ liệu hiện có
        return Math.Max(9L, Math.Max(maxId, Math.Max(countAll, maxFromCode)));
    }

    /// <summary>Phải gọi trong transaction ghi SQLite; các lối tạo sản phẩm khác tái sử dụng để chống cấp trùng.</summary>
    public static string NextSku(SqliteConnection c, SqliteTransaction? tx = null)
    {
        static void Run(SqliteConnection connection, SqliteTransaction? transaction, string sql)
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = sql; command.ExecuteNonQuery();
        }
        static object? ReadOne(SqliteConnection connection, SqliteTransaction? transaction, string sql)
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = sql; return command.ExecuteScalar();
        }
        Run(c, tx, "INSERT OR IGNORE INTO v7_sku_sequences(prefix,last_number) VALUES('DX',0)");
        while (true)
        {
            Run(c, tx, "UPDATE v7_sku_sequences SET last_number=last_number+1 WHERE prefix='DX'");
            var n = Convert.ToInt64(ReadOne(c, tx, "SELECT last_number FROM v7_sku_sequences WHERE prefix='DX'") ?? 0L);
            var sku = "DX" + n.ToString("D5");
            using var command = c.CreateCommand(); command.Transaction = tx;
            command.CommandText = "SELECT COUNT(*) FROM products WHERE sku=$s";
            command.Parameters.AddWithValue("$s", sku);
            if (Convert.ToInt64(command.ExecuteScalar() ?? 0L) == 0) return sku;
        }
    }

    /// <summary>Phải gọi trong transaction ghi SQLite; tự động sinh Mã khách hàng theo thứ tự bắt đầu từ KH00010, KH00011...</summary>
    public static string NextCustomerCode(SqliteConnection c, SqliteTransaction? tx = null)
    {
        static void Run(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string, object?)[] p)
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var (k, v) in p) command.Parameters.AddWithValue(k, v ?? DBNull.Value);
            command.ExecuteNonQuery();
        }
        static long ReadLong(SqliteConnection connection, SqliteTransaction? transaction, string sql)
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = sql; return Convert.ToInt64(command.ExecuteScalar() ?? 0L);
        }
        var maxExisting = GetMaxExistingCustomerNumber(c, tx);
        Run(c, tx, "INSERT OR IGNORE INTO v7_sku_sequences(prefix,last_number) VALUES('KH',9)");
        Run(c, tx, "UPDATE v7_sku_sequences SET last_number=MAX(last_number,$max) WHERE prefix='KH'", ("$max", maxExisting));
        while (true)
        {
            Run(c, tx, "UPDATE v7_sku_sequences SET last_number=last_number+1 WHERE prefix='KH'");
            var n = ReadLong(c, tx, "SELECT last_number FROM v7_sku_sequences WHERE prefix='KH'");
            var code = "KH" + n.ToString("D5");
            using var command = c.CreateCommand(); command.Transaction = tx;
            command.CommandText = "SELECT COUNT(*) FROM customers WHERE code=$c";
            command.Parameters.AddWithValue("$c", code);
            if (Convert.ToInt64(command.ExecuteScalar() ?? 0L) == 0) return code;
        }
    }

    /// <summary>Xem trước mã khách hàng tiếp theo để hiển thị trên form Thêm mới.</summary>
    public string PeekNextCustomerCode()
    {
        using var c = Open();
        var seq = Num(c, "SELECT COALESCE((SELECT last_number FROM v7_sku_sequences WHERE prefix='KH'),9)");
        var maxExisting = GetMaxExistingCustomerNumber(c);
        var n = Math.Max(seq, maxExisting) + 1;
        while (Num(c, "SELECT COUNT(*) FROM customers WHERE code=$c", ("$c", "KH" + n.ToString("D5"))) > 0)
        {
            n++;
        }
        return "KH" + n.ToString("D5");
    }

    public List<Choice> SupplierGroupChoices() { using var c = Open(); return Read(c, "SELECT id,code,name FROM supplier_groups WHERE deleted_at IS NULL ORDER BY name", r => new Choice(r.GetInt64(0), Txt(r, 1), Txt(r, 2))); }
    public List<Choice> CustomerGroupChoices()
    {
        using var c = Open();
        return Read(c, @"
            SELECT g.id, g.code, g.name, g.parent_id, COALESCE(pg.name, '')
            FROM customer_groups g
            LEFT JOIN customer_groups pg ON pg.id = g.parent_id AND pg.deleted_at IS NULL
            WHERE g.deleted_at IS NULL
            ORDER BY COALESCE(pg.name, g.name) ASC, CASE WHEN g.parent_id IS NULL THEN 0 ELSE 1 END ASC, g.name ASC",
            r => new Choice(r.GetInt64(0), Txt(r, 1), Txt(r, 2), Opt(r, 3), Txt(r, 4)));
    }
    public List<Choice> ProductGroupChoices() { using var c = Open(); return Read(c, "SELECT id,code,name FROM product_groups WHERE deleted_at IS NULL ORDER BY name", r => new Choice(r.GetInt64(0), Txt(r, 1), Txt(r, 2))); }
    public List<Choice> InstallerChoices() { using var c = Open(); return Read(c, "SELECT id,code,full_name FROM employees WHERE is_active=1 AND deleted_at IS NULL ORDER BY full_name", r => new Choice(r.GetInt64(0), Txt(r, 1), Txt(r, 2))); }
    public List<Choice> SellerChoices() { using var c = Open(); return Read(c, "SELECT id,code,full_name FROM v7_sellers WHERE is_active=1 AND deleted_at IS NULL ORDER BY id ASC, full_name ASC", r => new Choice(r.GetInt64(0), Txt(r, 1), Txt(r, 2))); }
    public List<SupplierGroup> SupplierGroups() { using var c = Open(); return Read(c, "SELECT g.id,g.code,g.name,COUNT(s.id) FROM supplier_groups g LEFT JOIN suppliers s ON s.group_id=g.id AND s.deleted_at IS NULL WHERE g.deleted_at IS NULL GROUP BY g.id ORDER BY g.name", r => new SupplierGroup(r.GetInt64(0), Txt(r, 1), Txt(r, 2), r.GetInt64(3))); }
    public List<Supplier> Suppliers()
    {
        using var c = Open();
        return Read(c, @"
            SELECT s.id, s.code, s.name, s.group_id, COALESCE(g.name,'Chưa phân nhóm'),
                   COALESCE(s.phone,''), COALESCE(s.tax_code,''), COALESCE(s.address,''),
                   COALESCE(s.bank_name,''), COALESCE(s.bank_account_holder,''), COALESCE(s.bank_account_number,'')
            FROM suppliers s
            LEFT JOIN supplier_groups g ON g.id = s.group_id
            WHERE s.deleted_at IS NULL
            ORDER BY s.name",
            r => new Supplier(r.GetInt64(0), Txt(r, 1), Txt(r, 2), Opt(r, 3), Txt(r, 4), Txt(r, 5), Txt(r, 6), Txt(r, 7), Txt(r, 8), Txt(r, 9), Txt(r, 10)));
    }
    public List<Area> Areas() { using var c = Open(); return Read(c, "SELECT a.id,a.code,a.name,COUNT(w.id) FROM warehouse_areas a LEFT JOIN warehouses w ON w.area_id=a.id AND w.deleted_at IS NULL WHERE a.deleted_at IS NULL GROUP BY a.id ORDER BY a.name", r => new Area(r.GetInt64(0), Txt(r, 1), Txt(r, 2), r.GetInt64(3))); }
    public List<Warehouse> Warehouses()
    {
        using var c = Open();
        return Read(c, @"
            SELECT w.id, w.code, w.name, w.area_id, COALESCE(a.name,''), COALESCE(w.address,''),
                   (SELECT COUNT(*) FROM stock_units u LEFT JOIN customers cu ON cu.id=u.customer_id
                    WHERE u.deleted_at IS NULL
                      AND (u.warehouse_id=w.id
                           OR (u.warehouse_id IS NULL AND cu.name=w.name)
                           OR (u.consigned_order_id IS NOT NULL AND EXISTS (SELECT 1 FROM v7_orders ok WHERE ok.id=u.consigned_order_id AND ok.warehouse_id=w.id AND ok.deleted_at IS NULL)))),
                   (SELECT COUNT(*) FROM stock_units u
                    WHERE u.deleted_at IS NULL AND u.status='IN_STOCK' AND u.warehouse_id=w.id),
                   (SELECT COUNT(*) FROM stock_units u LEFT JOIN customers cu ON cu.id=u.customer_id
                    WHERE u.deleted_at IS NULL AND u.status IN ('INSTALLED','WARRANTY')
                      AND (u.warehouse_id=w.id OR cu.name=w.name OR EXISTS (SELECT 1 FROM activations ac JOIN v7_orders o2 ON o2.id=ac.v7_order_id WHERE ac.stock_unit_id=u.id AND o2.warehouse_id=w.id AND ac.deleted_at IS NULL AND o2.deleted_at IS NULL))),
                   (SELECT COUNT(*) FROM stock_units u LEFT JOIN customers cu ON cu.id=u.customer_id
                    WHERE u.deleted_at IS NULL AND u.status IN ('CONSIGNED','TECHNICIAN')
                      AND (u.warehouse_id=w.id OR cu.name=w.name OR (u.consigned_order_id IS NOT NULL AND EXISTS (SELECT 1 FROM v7_orders ok WHERE ok.id=u.consigned_order_id AND ok.warehouse_id=w.id AND ok.deleted_at IS NULL)))),
                   COALESCE((SELECT SUM(q.delta_qty) FROM quantity_movements q WHERE q.warehouse_id=w.id AND q.deleted_at IS NULL), 0)
            FROM warehouses w
            LEFT JOIN warehouse_areas a ON a.id=w.area_id
            WHERE w.deleted_at IS NULL
            ORDER BY CASE WHEN UPPER(w.code)='KHO-TNM' OR w.id=1 THEN 0 ELSE 1 END, w.id ASC",
            r => new Warehouse(r.GetInt64(0), Txt(r, 1), Txt(r, 2), Opt(r, 3), Txt(r, 4), Txt(r, 5), r.GetInt64(6), r.GetInt64(7), r.GetInt64(8), r.GetInt64(9), r.GetInt64(10)));
    }

    public (List<WarehouseImeiItem> Imeis, List<WarehouseQuantityItem> Quantities) WarehouseInventoryDetails(long warehouseId)
    {
        using var c = Open();
        var imeis = Read(c, @"
            SELECT u.id,
                   u.imei,
                   p.id,
                   p.sku,
                   p.name,
                   u.status,
                   CASE
                     WHEN u.status='IN_STOCK' THEN COALESCE(uw.name, tw.name, '-')
                     WHEN u.status='CONSIGNED' THEN COALESCE(NULLIF(u.consigned_holder_name,''), cu.name, '-')
                     WHEN u.status='TECHNICIAN' THEN COALESCE(NULLIF(u.consigned_holder_name,''), e.full_name, '-')
                     WHEN u.status IN ('INSTALLED','WARRANTY') THEN COALESCE(act_cu.name, cu.name, '-')
                     ELSE 'Nhà cung cấp'
                   END AS holder,
                   COALESCE(act.plate_no, ''),
                   COALESCE(
                     (SELECT ok.code FROM v7_orders ok WHERE ok.id = u.consigned_order_id AND ok.deleted_at IS NULL LIMIT 1),
                     (SELECT o2.code FROM v7_orders o2 WHERE o2.id = act.v7_order_id AND o2.deleted_at IS NULL LIMIT 1),
                     ''
                   ) AS order_code,
                   COALESCE(u.updated_at, ''),
                   COALESCE(act.expires_at, ''),
                   COALESCE(
                     CASE WHEN u.status IN ('CONSIGNED','TECHNICIAN') AND u.consigned_order_id IS NOT NULL
                          THEN (SELECT 'Đơn ký gửi ' || ok.code || CASE WHEN COALESCE(ok.notes,'')<>'' THEN ' · ' || ok.notes ELSE '' END FROM v7_orders ok WHERE ok.id=u.consigned_order_id AND ok.deleted_at IS NULL LIMIT 1)
                          ELSE NULL END,
                     (SELECT tx.notes FROM inventory_transaction_lines tl JOIN inventory_transactions tx ON tx.id=tl.transaction_id
                      WHERE tl.stock_unit_id=u.id AND tl.deleted_at IS NULL AND tx.deleted_at IS NULL ORDER BY tl.id DESC LIMIT 1),
                     ''
                   ) AS notes
            FROM stock_units u
            JOIN products p ON p.id = u.product_id
            JOIN warehouses tw ON tw.id = $w
            LEFT JOIN warehouses uw ON uw.id = u.warehouse_id
            LEFT JOIN customers cu ON cu.id = u.customer_id
            LEFT JOIN employees e ON e.id = u.employee_id
            LEFT JOIN activations act ON act.id = (
                SELECT a1.id FROM activations a1
                WHERE a1.stock_unit_id = u.id AND a1.deleted_at IS NULL
                ORDER BY a1.id DESC LIMIT 1
            )
            LEFT JOIN customers act_cu ON act_cu.id = act.customer_id
            WHERE u.deleted_at IS NULL
              AND (
                  u.warehouse_id = $w
                  OR (u.warehouse_id IS NULL AND cu.name = tw.name)
                  OR (u.consigned_order_id IS NOT NULL AND EXISTS (SELECT 1 FROM v7_orders ok WHERE ok.id = u.consigned_order_id AND ok.warehouse_id = $w AND ok.deleted_at IS NULL))
                  OR (act.v7_order_id IS NOT NULL AND EXISTS (SELECT 1 FROM v7_orders o2 WHERE o2.id = act.v7_order_id AND o2.warehouse_id = $w AND o2.deleted_at IS NULL))
              )
            ORDER BY
              CASE u.status
                WHEN 'IN_STOCK' THEN 0
                WHEN 'CONSIGNED' THEN 1
                WHEN 'TECHNICIAN' THEN 2
                WHEN 'WARRANTY' THEN 3
                ELSE 4
              END ASC,
              p.sku ASC,
              u.id DESC",
            r => new WarehouseImeiItem(
                r.GetInt64(0),
                Txt(r, 1),
                r.GetInt64(2),
                Txt(r, 3),
                Txt(r, 4),
                Txt(r, 5),
                Txt(r, 6),
                Txt(r, 7),
                Txt(r, 8),
                Txt(r, 9),
                Txt(r, 10),
                Txt(r, 11)),
            ("$w", warehouseId));

        var quantities = Read(c, @"
            SELECT p.id,
                   p.sku,
                   p.name,
                   COALESCE(m.unit, 'Cái'),
                   p.is_serialized,
                   COALESCE(l.code, 'MAIN'),
                   COALESCE(l.name, 'Mặc định'),
                   COALESCE(SUM(q.delta_qty), 0) AS qty
            FROM quantity_movements q
            JOIN products p ON p.id = q.product_id
            LEFT JOIN product_catalog_metadata m ON m.product_id = p.id
            LEFT JOIN warehouse_locations l ON l.id = q.location_id
            WHERE q.warehouse_id = $w
              AND q.deleted_at IS NULL
              AND p.deleted_at IS NULL
            GROUP BY p.id, q.location_id
            HAVING COALESCE(SUM(q.delta_qty), 0) <> 0
            ORDER BY p.is_serialized DESC, p.sku ASC, l.code ASC",
            r => new WarehouseQuantityItem(
                r.GetInt64(0),
                Txt(r, 1),
                Txt(r, 2),
                Txt(r, 3),
                r.GetInt64(4) == 1,
                Txt(r, 5),
                Txt(r, 6),
                r.GetInt64(7)),
            ("$w", warehouseId));

        return (imeis, quantities);
    }
    public List<Product> Products() { using var c = Open(); return Read(c, "SELECT id,sku,name,group_id,group_name,is_active FROM v7_product_master WHERE is_active=1 ORDER BY id DESC", r => new Product(r.GetInt64(0), Txt(r, 1), Txt(r, 2), r.GetInt64(3), Txt(r, 4), r.GetInt64(5) == 1)); }
    public List<Customer> Customers()
    {
        using var c = Open();
        return Read(c, @"
            SELECT c.id, c.code, c.name, c.group_id, COALESCE(g.name,''),
                   COALESCE(c.phone,''), COALESCE(c.address,''),
                   COALESCE(s.code||' — '||s.full_name, NULLIF(c.source_name,''), ''),
                   COALESCE(c.representative_name,''), c.seller_id,
                   c.sub_group_id, COALESCE(sg.name,''),
                   (SELECT COUNT(*) FROM activations a WHERE a.customer_id = c.id AND a.deleted_at IS NULL),
                   (SELECT COUNT(*) FROM v7_orders o WHERE o.customer_id = c.id AND o.deleted_at IS NULL AND o.status = 'COMPLETED' AND COALESCE(o.order_kind, 'INSTALL') NOT IN ('RENEWAL', 'CONSIGNMENT'))
            FROM customers c
            LEFT JOIN customer_groups g ON g.id=c.group_id
            LEFT JOIN customer_groups sg ON sg.id=c.sub_group_id AND sg.deleted_at IS NULL
            LEFT JOIN v7_sellers s ON s.id=c.seller_id
            WHERE c.deleted_at IS NULL
            ORDER BY c.id ASC",
            r => new Customer(r.GetInt64(0), Txt(r, 1), Txt(r, 2), Opt(r, 3), Txt(r, 4), Txt(r, 5), Txt(r, 6), Txt(r, 7), Txt(r, 8), Opt(r, 9), Opt(r, 10), Txt(r, 11), r.GetInt64(12), r.GetInt64(13)));
    }
    public string PeekNextSellerCode()
    {
        using var c = Open();
        var n = Num(c, "SELECT COALESCE(MAX(id),0)+1 FROM v7_sellers");
        while (Num(c, "SELECT COUNT(*) FROM v7_sellers WHERE code=$c", ("$c", $"SL{n:D3}")) > 0)
        {
            n++;
        }
        return $"SL{n:D3}";
    }

    private const string SellerOrderPeriodYmSql =
        "substr(CASE WHEN length(trim(COALESCE(o.activated_at,'')))>=7 AND substr(trim(COALESCE(o.activated_at,'')),5,1)='-' THEN trim(o.activated_at) WHEN o.completed_at IS NOT NULL THEN datetime(o.completed_at,'+7 hours') ELSE datetime(o.created_at,'+7 hours') END, 1, 7)";

    private const string SellerInvPeriodYmSql =
        "substr(CASE WHEN length(trim(COALESCE(i.issued_at,'')))>=7 AND substr(trim(COALESCE(i.issued_at,'')),5,1)='-' THEN trim(i.issued_at) ELSE datetime(i.created_at,'+7 hours') END, 1, 7)";

    private const string SellerRenPeriodYmSql =
        "substr(CASE WHEN length(trim(COALESCE(r.renewed_at,'')))>=7 AND substr(trim(COALESCE(r.renewed_at,'')),5,1)='-' THEN trim(r.renewed_at) ELSE datetime(r.created_at,'+7 hours') END, 1, 7)";

    private const string ResolvedOrderSellerIdSql = @"
        COALESCE(
            o.seller_record_id,
            cu.seller_id,
            (SELECT s2.id FROM v7_sellers s2
             WHERE s2.deleted_at IS NULL AND o.sale_source LIKE '%'||s2.code||'%'
             ORDER BY s2.id ASC LIMIT 1),
            (SELECT s2.id FROM v7_sellers s2
             WHERE s2.deleted_at IS NULL AND o.sale_source LIKE '%'||s2.full_name||'%'
             ORDER BY s2.id ASC LIMIT 1)
        )";

    private const string ResolvedRenewalSellerIdSql = @"
        COALESCE(
            r.seller_id,
            (SELECT s2.id FROM v7_sellers s2
             WHERE s2.deleted_at IS NULL AND r.seller_name LIKE '%'||s2.code||'%'
             ORDER BY s2.id ASC LIMIT 1),
            (SELECT s2.id FROM v7_sellers s2
             WHERE s2.deleted_at IS NULL AND r.seller_name LIKE '%'||s2.full_name||'%'
             ORDER BY s2.id ASC LIMIT 1)
        )";

    public List<SellerPeriodOption> SellerAvailablePeriods()
    {
        using var c = Open();
        var map = new Dictionary<string, (long OrdCnt, long DevQty, long OrdRev, long RenCnt, long RenRev)>(StringComparer.OrdinalIgnoreCase);
        var curYm = DateTime.Today.ToString("yyyy-MM");
        map[curYm] = (0, 0, 0, 0, 0);

        var ordRows = Read(c, $@"
            SELECT {SellerOrderPeriodYmSql} AS ym,
                   COUNT(*),
                   COALESCE(SUM(COALESCE((SELECT SUM(l.quantity) FROM v7_order_lines l WHERE l.order_id = o.id AND l.deleted_at IS NULL), o.quantity, 1)), 0),
                   COALESCE(SUM(o.unit_price_vnd), 0)
            FROM v7_orders o
            WHERE o.deleted_at IS NULL
              AND o.status = 'COMPLETED'
              AND COALESCE(o.order_kind, 'INSTALL') NOT IN ('RENEWAL', 'CONSIGNMENT')
              AND COALESCE(o.unit_price_vnd, 0) > 0
            GROUP BY ym",
            r => (Ym: Txt(r, 0), Cnt: r.GetInt64(1), Qty: r.GetInt64(2), Rev: r.GetInt64(3)));

        foreach (var x in ordRows.Where(x => x.Ym.Length == 7))
        {
            map.TryGetValue(x.Ym, out var cur);
            map[x.Ym] = (cur.OrdCnt + x.Cnt, cur.DevQty + x.Qty, cur.OrdRev + x.Rev, cur.RenCnt, cur.RenRev);
        }

        var renRows = Read(c, $@"
            SELECT {SellerRenPeriodYmSql} AS ym,
                   COUNT(*),
                   COALESCE(SUM(r.amount_vnd), 0)
            FROM renewals r
            JOIN activations a ON a.id = r.activation_id
            WHERE r.deleted_at IS NULL AND a.deleted_at IS NULL
            GROUP BY ym",
            r => (Ym: Txt(r, 0), Cnt: r.GetInt64(1), Rev: r.GetInt64(2)));

        foreach (var x in renRows.Where(x => x.Ym.Length == 7))
        {
            map.TryGetValue(x.Ym, out var cur);
            map[x.Ym] = (cur.OrdCnt, cur.DevQty, cur.OrdRev, cur.RenCnt + x.Cnt, cur.RenRev + x.Rev);
        }

        return map
            .OrderByDescending(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv =>
            {
                var ym = kv.Key;
                var lbl = ym.Length == 7 ? $"Tháng {ym[5..7]}/{ym[..4]}" : ym;
                var v = kv.Value;
                return new SellerPeriodOption(ym, lbl, v.OrdCnt, v.DevQty, v.OrdRev, v.RenCnt, v.RenRev);
            })
            .ToList();
    }

    public List<Seller> Sellers(string? periodYm = null)
    {
        using var c = Open();
        var normYm = string.IsNullOrWhiteSpace(periodYm) || string.Equals(periodYm.Trim(), "ALL", StringComparison.OrdinalIgnoreCase)
            ? null
            : periodYm.Trim();

        var ordPeriodCond = $"AND ($ym IS NULL OR ({SellerOrderPeriodYmSql}) = $ym)";
        var invPeriodCond = $"AND ($ym IS NULL OR ({SellerInvPeriodYmSql}) = $ym)";
        var renPeriodCond = $"AND ($ym IS NULL OR ({SellerRenPeriodYmSql}) = $ym)";

        return Read(c, $@"
            SELECT s.id, s.code, s.full_name, COALESCE(s.phone,''), COALESCE(s.department,'Kinh doanh / Sale'),
                   COALESCE(s.order_commission_vnd,0), COALESCE(s.renewal_commission_vnd,0), COALESCE(s.notes,''),
                   (SELECT COUNT(*) FROM customers cu
                    WHERE cu.deleted_at IS NULL
                      AND COALESCE(cu.seller_id, (SELECT s2.id FROM v7_sellers s2 WHERE s2.deleted_at IS NULL AND (cu.source_name LIKE '%'||s2.code||'%' OR cu.source_name LIKE '%'||s2.full_name||'%') ORDER BY s2.id ASC LIMIT 1)) = s.id),
                   (SELECT COUNT(*) FROM v7_orders o LEFT JOIN customers cu ON cu.id=o.customer_id
                    WHERE o.deleted_at IS NULL AND o.status<>'CANCELLED' AND COALESCE(o.order_kind,'INSTALL') NOT IN ('RENEWAL','CONSIGNMENT') AND COALESCE(o.unit_price_vnd,0)>0 {ordPeriodCond}
                      AND ({ResolvedOrderSellerIdSql})=s.id)
                   + (SELECT COUNT(*) FROM invoices i JOIN customers cu ON cu.id=i.customer_id
                      WHERE i.deleted_at IS NULL AND i.invoice_type='SALE' AND i.v7_order_id IS NULL AND i.invoice_no NOT LIKE 'HD-KH%' AND i.status<>'VOID' AND cu.seller_id=s.id {invPeriodCond}),
                   (SELECT COUNT(*) FROM v7_orders o LEFT JOIN customers cu ON cu.id=o.customer_id
                    WHERE o.deleted_at IS NULL AND o.status='COMPLETED' AND COALESCE(o.order_kind,'INSTALL') NOT IN ('RENEWAL','CONSIGNMENT') AND COALESCE(o.unit_price_vnd,0)>0 {ordPeriodCond}
                      AND ({ResolvedOrderSellerIdSql})=s.id)
                   + (SELECT COUNT(*) FROM invoices i JOIN customers cu ON cu.id=i.customer_id
                      WHERE i.deleted_at IS NULL AND i.invoice_type='SALE' AND i.v7_order_id IS NULL AND i.invoice_no NOT LIKE 'HD-KH%' AND i.status<>'VOID' AND cu.seller_id=s.id {invPeriodCond}),
                   (SELECT COALESCE(SUM(COALESCE((SELECT SUM(l.quantity) FROM v7_order_lines l WHERE l.order_id=o.id AND l.deleted_at IS NULL), o.quantity, 1)), 0)
                    FROM v7_orders o LEFT JOIN customers cu ON cu.id=o.customer_id
                    WHERE o.deleted_at IS NULL AND o.status='COMPLETED' AND COALESCE(o.order_kind,'INSTALL') NOT IN ('RENEWAL','CONSIGNMENT') AND COALESCE(o.unit_price_vnd,0)>0 {ordPeriodCond}
                      AND ({ResolvedOrderSellerIdSql})=s.id)
                   + (SELECT COALESCE(SUM(il.quantity),0) FROM invoices i JOIN invoice_lines il ON il.invoice_id=i.id JOIN products p ON p.id=il.product_id JOIN customers cu ON cu.id=i.customer_id
                      WHERE i.deleted_at IS NULL AND il.deleted_at IS NULL AND i.invoice_type='SALE' AND i.v7_order_id IS NULL AND i.invoice_no NOT LIKE 'HD-KH%' AND p.is_serialized=1 AND i.status<>'VOID' AND cu.seller_id=s.id {invPeriodCond}),
                   (SELECT COALESCE(SUM(o.unit_price_vnd),0) FROM v7_orders o LEFT JOIN customers cu ON cu.id=o.customer_id
                    WHERE o.deleted_at IS NULL AND o.status='COMPLETED' AND COALESCE(o.order_kind,'INSTALL') NOT IN ('RENEWAL','CONSIGNMENT') AND COALESCE(o.unit_price_vnd,0)>0 {ordPeriodCond}
                      AND ({ResolvedOrderSellerIdSql})=s.id)
                   + (SELECT COALESCE(SUM(i.amount_vnd),0) FROM invoices i JOIN customers cu ON cu.id=i.customer_id
                      WHERE i.deleted_at IS NULL AND i.invoice_type='SALE' AND i.v7_order_id IS NULL AND i.invoice_no NOT LIKE 'HD-KH%' AND i.status<>'VOID' AND cu.seller_id=s.id {invPeriodCond}),
                   (SELECT COUNT(*) FROM renewals r JOIN activations a ON a.id=r.activation_id
                    WHERE r.deleted_at IS NULL AND a.deleted_at IS NULL {renPeriodCond}
                      AND ({ResolvedRenewalSellerIdSql})=s.id),
                   (SELECT COALESCE(SUM(r.amount_vnd),0) FROM renewals r JOIN activations a ON a.id=r.activation_id
                    WHERE r.deleted_at IS NULL AND a.deleted_at IS NULL {renPeriodCond}
                      AND ({ResolvedRenewalSellerIdSql})=s.id)
            FROM v7_sellers s
            WHERE s.deleted_at IS NULL
            ORDER BY s.id ASC",
            r => new Seller(
                r.GetInt64(0),
                Txt(r, 1),
                Txt(r, 2),
                Txt(r, 3),
                Txt(r, 4),
                r.GetInt64(5),
                r.GetInt64(6),
                Txt(r, 7),
                r.GetInt64(8),
                r.GetInt64(9),
                r.GetInt64(10),
                r.GetInt64(11),
                r.GetInt64(12),
                r.GetInt64(13),
                r.GetInt64(14)),
            ("$ym", normYm));
    }

    public List<SellerActivityLogItem> SellerWorkLogs(long sellerId, string? periodYm = null)
    {
        using var c = Open();
        var normYm = string.IsNullOrWhiteSpace(periodYm) || string.Equals(periodYm.Trim(), "ALL", StringComparison.OrdinalIgnoreCase)
            ? null
            : periodYm.Trim();

        var rates = Read(c, "SELECT COALESCE(order_commission_vnd,0), COALESCE(renewal_commission_vnd,0) FROM v7_sellers WHERE id=$s",
            r => (OrdRate: r.GetInt64(0), RenRate: r.GetInt64(1)), ("$s", sellerId)).FirstOrDefault();

        var list = new List<SellerActivityLogItem>();

        var orders = Read(c, $@"
            SELECT o.id,
                   COALESCE(o.code, ''),
                   COALESCE(o.order_kind, 'INSTALL'),
                   COALESCE(o.status, ''),
                   COALESCE(NULLIF(TRIM(o.activated_at), ''), datetime(COALESCE(o.completed_at, o.created_at), '+7 hours'), ''),
                   {SellerOrderPeriodYmSql},
                   COALESCE(cu.name, ''),
                   COALESCE(NULLIF(TRIM(o.plate_no), ''), COALESCE(o.contact_name, '')),
                   COALESCE((SELECT GROUP_CONCAT(p.sku||' ×'||l.quantity, ', ') FROM v7_order_lines l JOIN products p ON p.id=l.product_id WHERE l.order_id=o.id AND l.deleted_at IS NULL), ''),
                   COALESCE((SELECT SUM(l.quantity) FROM v7_order_lines l WHERE l.order_id=o.id AND l.deleted_at IS NULL), o.quantity, 1),
                   COALESCE(o.unit_price_vnd, 0)
            FROM v7_orders o
            LEFT JOIN customers cu ON cu.id = o.customer_id
            WHERE o.deleted_at IS NULL
              AND o.status <> 'CANCELLED'
              AND COALESCE(o.order_kind, 'INSTALL') NOT IN ('RENEWAL', 'CONSIGNMENT')
              AND COALESCE(o.unit_price_vnd, 0) > 0
              AND ($ym IS NULL OR ({SellerOrderPeriodYmSql}) = $ym)
              AND ({ResolvedOrderSellerIdSql}) = $sid
            ORDER BY o.id DESC",
            r =>
            {
                var st = Txt(r, 3);
                var qty = r.GetInt64(9);
                return new SellerActivityLogItem(
                    Kind: Txt(r, 2) == "COMMERCIAL" ? "Đơn thương mại" : "Đơn lắp đặt",
                    RecordId: r.GetInt64(0),
                    Code: Txt(r, 1),
                    Status: VnLabels.OrderStatus(st),
                    OccurredAt: Txt(r, 4),
                    PeriodYm: Txt(r, 5),
                    CustomerName: Txt(r, 6),
                    ContactOrPlate: Txt(r, 7),
                    ProductSummary: Txt(r, 8),
                    DeviceQty: qty,
                    RevenueVnd: r.GetInt64(10),
                    EstimatedCommissionVnd: st == "COMPLETED" ? qty * rates.OrdRate : 0);
            },
            ("$ym", normYm), ("$sid", sellerId));

        list.AddRange(orders);

        var rens = Read(c, $@"
            SELECT r.id,
                   COALESCE(NULLIF(TRIM(vo.code), ''), 'GH#' || r.id),
                   COALESCE(NULLIF(TRIM(r.renewed_at), ''), datetime(r.created_at, '+7 hours'), ''),
                   {SellerRenPeriodYmSql},
                   COALESCE(cu.name, ''),
                   COALESCE(NULLIF(TRIM(a.plate_no), ''), COALESCE(u.imei, '')),
                   COALESCE(p.sku || ' — ' || p.name, ''),
                   COALESCE(r.amount_vnd, 0)
            FROM renewals r
            JOIN activations a ON a.id = r.activation_id
            LEFT JOIN stock_units u ON u.id = a.stock_unit_id
            LEFT JOIN products p ON p.id = a.product_id
            LEFT JOIN customers cu ON cu.id = a.customer_id
            LEFT JOIN v7_orders vo ON vo.id = r.v7_order_id AND vo.deleted_at IS NULL
            WHERE r.deleted_at IS NULL
              AND a.deleted_at IS NULL
              AND ($ym IS NULL OR ({SellerRenPeriodYmSql}) = $ym)
              AND ({ResolvedRenewalSellerIdSql}) = $sid
            ORDER BY r.id DESC",
            r => new SellerActivityLogItem(
                Kind: "Gia hạn thiết bị",
                RecordId: r.GetInt64(0),
                Code: Txt(r, 1),
                Status: "Đã gia hạn",
                OccurredAt: Txt(r, 2),
                PeriodYm: Txt(r, 3),
                CustomerName: Txt(r, 4),
                ContactOrPlate: Txt(r, 5),
                ProductSummary: Txt(r, 6),
                DeviceQty: 1,
                RevenueVnd: r.GetInt64(7),
                EstimatedCommissionVnd: rates.RenRate),
            ("$ym", normYm), ("$sid", sellerId));

        list.AddRange(rens);
        return list
            .OrderByDescending(x => x.PeriodYm, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(x => x.OccurredAt, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(x => x.RecordId)
            .ToList();
    }
    public string PeekNextInstallerCode()
    {
        using var c = Open();
        var n = Num(c, "SELECT COALESCE(MAX(id),0)+1 FROM employees");
        while (Num(c, "SELECT COUNT(*) FROM employees WHERE code=$c", ("$c", $"KT{n:D3}")) > 0)
        {
            n++;
        }
        return $"KT{n:D3}";
    }

    public List<Installer> Installers()
    {
        using var c = Open();
        var disbByEmp = LoadDisbursementsByInstaller(c);
        var rates = Read(c, "SELECT r.employee_id,r.product_id,p.sku,p.name,r.install_rate_vnd FROM v7_installer_product_rates r JOIN products p ON p.id=r.product_id WHERE r.deleted_at IS NULL AND p.deleted_at IS NULL AND r.install_rate_vnd > 0 ORDER BY p.sku",
            r => new { EmpId = r.GetInt64(0), Chip = new InstallerRateChip(r.GetInt64(1), Txt(r, 2), Txt(r, 3), r.GetInt64(4)) });
        var chipMap = rates.GroupBy(x => x.EmpId).ToDictionary(g => g.Key, g => g.Select(x => x.Chip).ToList());
        var rateMap = chipMap.ToDictionary(kv => kv.Key, kv => string.Join(" · ", kv.Value.Select(x => $"{x.Sku}: {x.Rate:N0} đ")));

        const string matchInstallerWhere = @"
            o.deleted_at IS NULL
            AND o.status <> 'CANCELLED'
            AND COALESCE(o.order_kind, 'INSTALL') NOT IN ('RENEWAL', 'CONSIGNMENT')
            AND (o.installer_employee_id = e.id OR (o.installer_employee_id IS NULL AND LOWER(TRIM(COALESCE(o.installer, ''))) = LOWER(TRIM(e.full_name))))";

        return Read(c, $@"
            SELECT e.id,
                   e.code,
                   e.full_name,
                   e.department,
                   COALESCE(e.phone, ''),
                   (SELECT COUNT(*) FROM v7_orders o WHERE {matchInstallerWhere}) AS total_orders,
                   (SELECT COUNT(*) FROM v7_orders o WHERE {matchInstallerWhere} AND o.status = 'COMPLETED') AS completed_orders,
                   (SELECT COALESCE(SUM(COALESCE((SELECT SUM(l.quantity) FROM v7_order_lines l WHERE l.order_id = o.id AND l.deleted_at IS NULL), o.quantity, 1)), 0)
                    FROM v7_orders o WHERE {matchInstallerWhere} AND o.status = 'COMPLETED') AS completed_devices,
                   (SELECT COUNT(*) FROM v7_orders o WHERE {matchInstallerWhere} AND o.status <> 'COMPLETED') AS open_orders,
                   (SELECT COALESCE(SUM(COALESCE((SELECT SUM(l.quantity) FROM v7_order_lines l WHERE l.order_id = o.id AND l.deleted_at IS NULL), o.quantity, 1)), 0)
                    FROM v7_orders o WHERE {matchInstallerWhere} AND o.status <> 'COMPLETED') AS open_devices,
                   (SELECT COALESCE(SUM(COALESCE(o.installer_fee_vnd, 0)), 0)
                    FROM v7_orders o WHERE {matchInstallerWhere} AND o.status = 'COMPLETED') AS total_fee_vnd,
                   COALESCE((SELECT COALESCE(NULLIF(TRIM(o.activated_at), ''), NULLIF(TRIM(o.install_at), ''), o.completed_at, o.created_at)
                             FROM v7_orders o WHERE {matchInstallerWhere} ORDER BY o.id DESC LIMIT 1), '') AS last_installed_at
            FROM employees e
            WHERE e.deleted_at IS NULL
            ORDER BY e.id DESC, e.full_name ASC",
            r => {
                var id = r.GetInt64(0);
                var chips = chipMap.TryGetValue(id, out var list) ? list : [];
                var summary = rateMap.TryGetValue(id, out var s) && !string.IsNullOrWhiteSpace(s) ? s : "Chưa khai báo đơn giá SP";
                var disbs = disbByEmp.TryGetValue(id, out var dList) ? dList : [];
                var paidVnd = disbs.Sum(x => x.SignedOutAmountVnd);
                var outCnt = disbs.Count(x => !string.Equals(x.Direction, "IN", StringComparison.OrdinalIgnoreCase));
                var lastPaid = disbs.FirstOrDefault(x => !string.Equals(x.Direction, "IN", StringComparison.OrdinalIgnoreCase))?.DisplayPaidAt ?? "";
                return new Installer(
                    id,
                    Txt(r, 1),
                    Txt(r, 2),
                    Txt(r, 3),
                    Txt(r, 4),
                    summary,
                    chips,
                    TotalOrders: r.GetInt64(5),
                    CompletedOrders: r.GetInt64(6),
                    CompletedDevices: r.GetInt64(7),
                    OpenOrders: r.GetInt64(8),
                    OpenDevices: r.GetInt64(9),
                    TotalInstallerFeeVnd: r.GetInt64(10),
                    LastInstalledAt: Txt(r, 11),
                    PaidAmountVnd: paidVnd,
                    DisbursementCount: outCnt > 0 ? outCnt : disbs.Count,
                    LastPaidAt: lastPaid);
            });
    }

    public List<InstallerDisbursementItem> InstallerDisbursements(long employeeId)
    {
        if (employeeId <= 0) return [];
        using var c = Open();
        var map = LoadDisbursementsByInstaller(c, employeeId);
        return map.TryGetValue(employeeId, out var list) ? list : [];
    }

    private static bool HasTable(SqliteConnection c, string table) =>
        Num(c, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND LOWER(name)=LOWER($t)", ("$t", table)) > 0;

    private static HashSet<string> TableCols(SqliteConnection c, string table)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!HasTable(c, table)) return set;
        using var q = c.CreateCommand();
        q.CommandText = $"PRAGMA table_info(\"{table.Replace("\"", "\"\"")}\")";
        using var r = q.ExecuteReader();
        while (r.Read()) set.Add(r.GetString(1));
        return set;
    }

    private Dictionary<long, List<InstallerDisbursementItem>> LoadDisbursementsByInstaller(SqliteConnection c, long? onlyEmployeeId = null)
    {
        var result = new Dictionary<long, List<InstallerDisbursementItem>>();
        if (!HasTable(c, "employees") || !HasTable(c, "payments"))
            return result;

        var empCols = TableCols(c, "employees");
        var empDelCond = empCols.Contains("deleted_at") ? "WHERE deleted_at IS NULL" : "WHERE 1=1";
        if (onlyEmployeeId is > 0)
            empDelCond += $" AND id = {onlyEmployeeId.Value}";

        var employees = Read(c, $"SELECT id, TRIM(COALESCE(code,'')), TRIM(COALESCE(full_name,'')) FROM employees {empDelCond}",
            r => (Id: r.GetInt64(0), Code: Txt(r, 1), Name: Txt(r, 2)));
        if (employees.Count == 0)
            return result;

        foreach (var emp in employees)
            result[emp.Id] = [];

        static long? ResolveEmployeeByText((long Id, string Code, string Name)[] empList, long? explicitEmpId, string? installerText, string? notesOrPayee, bool allowPartialCodeOrPrefix = true)
        {
            if (explicitEmpId is > 0)
            {
                foreach (var e in empList)
                    if (e.Id == explicitEmpId.Value) return e.Id;
            }
            var cleanInst = (installerText ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(cleanInst))
            {
                foreach (var e in empList)
                {
                    if (!string.IsNullOrWhiteSpace(e.Name) && string.Equals(cleanInst, e.Name, StringComparison.OrdinalIgnoreCase))
                        return e.Id;
                    if (!string.IsNullOrWhiteSpace(e.Code) && string.Equals(cleanInst, e.Code, StringComparison.OrdinalIgnoreCase))
                        return e.Id;
                }
            }
            var cleanText = (notesOrPayee ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(cleanText))
            {
                foreach (var e in empList)
                {
                    if (!string.IsNullOrWhiteSpace(e.Name) && string.Equals(cleanText, e.Name, StringComparison.OrdinalIgnoreCase))
                        return e.Id;
                    if (allowPartialCodeOrPrefix)
                    {
                        if (!string.IsNullOrWhiteSpace(e.Name) && cleanText.StartsWith(e.Name + " —", StringComparison.OrdinalIgnoreCase))
                            return e.Id;
                        if (!string.IsNullOrWhiteSpace(e.Code) && cleanText.Contains(e.Code, StringComparison.OrdinalIgnoreCase))
                            return e.Id;
                    }
                }
            }
            return null;
        }

        var empArr = employees.ToArray();
        var payCols = TableCols(c, "payments");
        var hasExpCats = HasTable(c, "expense_categories") && payCols.Contains("expense_category_id");
        var hasPayAllocs = HasTable(c, "payment_allocations") && HasTable(c, "invoices");
        var paCols = TableCols(c, "payment_allocations");
        var invCols = TableCols(c, "invoices");
        var ordCols = TableCols(c, "v7_orders");

        // 1. Tải phân bổ thanh toán trên các hóa đơn SERVICE (Công lắp đặt kỹ thuật CL-...)
        var serviceAllocsByPayment = new Dictionary<long, List<(long EmpId, long AllocatedVnd, string InvoiceNo, string OrderCode, bool InvLocked)>>();
        if (hasPayAllocs)
        {
            var allocRows = Read(c, $@"
                SELECT pa.payment_id,
                       pa.allocated_vnd,
                       i.invoice_no,
                       COALESCE(i.notes, ''),
                       {(invCols.Contains("is_locked") ? "COALESCE(i.is_locked,0)" : "0")},
                       {(ordCols.Count > 0 ? "o.installer_employee_id, COALESCE(o.installer,''), COALESCE(o.code,'')" : "NULL, '', ''")}
                FROM payment_allocations pa
                JOIN invoices i ON i.id = pa.invoice_id
                {(ordCols.Count > 0 ? $"LEFT JOIN v7_orders o ON o.id = i.v7_order_id {(ordCols.Contains("deleted_at") ? "AND o.deleted_at IS NULL" : "")}" : "")}
                WHERE i.invoice_type = 'SERVICE'
                  AND COALESCE(i.status, '') <> 'VOID'
                  {(paCols.Contains("deleted_at") ? "AND pa.deleted_at IS NULL" : "")}
                  {(invCols.Contains("deleted_at") ? "AND i.deleted_at IS NULL" : "")}",
                r => (
                    PaymentId: r.GetInt64(0),
                    AllocVnd: r.GetInt64(1),
                    InvNo: Txt(r, 2),
                    InvNotes: Txt(r, 3),
                    InvLocked: r.GetInt64(4) == 1,
                    OrdEmpId: Opt(r, 5),
                    OrdInstaller: Txt(r, 6),
                    OrdCode: Txt(r, 7)));

            foreach (var ar in allocRows)
            {
                var matchedEmp = ResolveEmployeeByText(empArr, ar.OrdEmpId, ar.OrdInstaller, ar.InvNotes, allowPartialCodeOrPrefix: true);
                if (matchedEmp is > 0)
                {
                    if (!serviceAllocsByPayment.TryGetValue(ar.PaymentId, out var list))
                    {
                        list = [];
                        serviceAllocsByPayment[ar.PaymentId] = list;
                    }
                    list.Add((matchedEmp.Value, ar.AllocVnd, ar.InvNo, ar.OrdCode, ar.InvLocked));
                }
            }
        }

        // 2. Tải toàn bộ Phiếu Chi (và Phiếu Thu hoàn tạm ứng nhân sự nếu có) từ bảng payments của Kế toán
        var hasUsers = HasTable(c, "app_users") && payCols.Contains("created_by");
        var paidAtExpr = payCols.Contains("created_at")
            ? @"CASE
                  WHEN length(trim(COALESCE(p.paid_at,''))) > 10 THEN replace(substr(trim(COALESCE(p.paid_at,'')),1,19),'T',' ')
                  WHEN p.created_at IS NOT NULL AND substr(datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours'),1,10)=trim(COALESCE(p.paid_at,''))
                    THEN datetime(replace(substr(p.created_at,1,19),'T',' '),'+7 hours')
                  ELSE trim(COALESCE(p.paid_at,''))
                END"
            : "trim(COALESCE(p.paid_at,''))";

        var payRows = Read(c, $@"
            SELECT p.id,
                   p.payment_no,
                   p.direction,
                   {paidAtExpr} AS resolved_paid_at,
                   p.method,
                   p.amount_vnd,
                   COALESCE(p.notes, ''),
                   {(payCols.Contains("employee_id") ? "p.employee_id" : "NULL")},
                   {(payCols.Contains("supplier_id") ? "p.supplier_id" : "NULL")},
                   {(payCols.Contains("customer_id") ? "p.customer_id" : "NULL")},
                   {(payCols.Contains("seller_id") ? "p.seller_id" : "NULL")},
                   {(payCols.Contains("v7_order_id") ? "p.v7_order_id" : "NULL")},
                   {(payCols.Contains("payee_name") ? "COALESCE(p.payee_name,'')" : "''")},
                   {(payCols.Contains("reference_doc") ? "COALESCE(p.reference_doc,'')" : "''")},
                   {(payCols.Contains("is_locked") ? "COALESCE(p.is_locked,0)" : "0")},
                   {(hasExpCats ? "COALESCE(ec.code,''), COALESCE(ec.name,''), COALESCE(ec.target_entity,'')" : "'', '', ''")},
                   {(ordCols.Count > 0 && payCols.Contains("v7_order_id") ? "o.installer_employee_id, COALESCE(o.installer,''), COALESCE(o.code,'')" : "NULL, '', ''")},
                   {(hasUsers ? "CASE WHEN u.id IS NULL OR LOWER(COALESCE(u.username,''))='vanlt_it' THEN 'Kế toán / Hệ thống' ELSE COALESCE(NULLIF(TRIM(u.display_name),''), u.username) END" : "'Kế toán'")}
            FROM payments p
            {(hasExpCats ? "LEFT JOIN expense_categories ec ON ec.id = p.expense_category_id" : "")}
            {(ordCols.Count > 0 && payCols.Contains("v7_order_id") ? $"LEFT JOIN v7_orders o ON o.id = p.v7_order_id {(ordCols.Contains("deleted_at") ? "AND o.deleted_at IS NULL" : "")}" : "")}
            {(hasUsers ? "LEFT JOIN app_users u ON u.id = p.created_by" : "")}
            WHERE {(payCols.Contains("deleted_at") ? "p.deleted_at IS NULL" : "1=1")}
            ORDER BY resolved_paid_at DESC, p.id DESC",
            r => (
                Id: r.GetInt64(0),
                No: Txt(r, 1),
                Dir: Txt(r, 2),
                PaidAt: Txt(r, 3),
                Method: Txt(r, 4),
                Amount: r.GetInt64(5),
                Notes: Txt(r, 6),
                EmpId: Opt(r, 7),
                SupId: Opt(r, 8),
                CustId: Opt(r, 9),
                SellerId: Opt(r, 10),
                OrdId: Opt(r, 11),
                Payee: Txt(r, 12),
                RefDoc: Txt(r, 13),
                Locked: r.GetInt64(14) == 1,
                CatCode: Txt(r, 15),
                CatName: Txt(r, 16),
                CatTarget: Txt(r, 17),
                OrdEmpId: Opt(r, 18),
                OrdInstaller: Txt(r, 19),
                OrdCode: Txt(r, 20),
                CreatedBy: Txt(r, 21)));

        foreach (var p in payRows)
        {
            serviceAllocsByPayment.TryGetValue(p.Id, out var pAllocs);
            var catLabel = !string.IsNullOrWhiteSpace(p.CatName)
                ? p.CatName
                : (p.Dir == "IN" ? "Thu hoàn tạm ứng Kỹ thuật" : "Chi công kỹ thuật / Đơn vị lắp đặt");
            var catCode = !string.IsNullOrWhiteSpace(p.CatCode)
                ? p.CatCode
                : (p.Dir == "IN" ? "THU_HOAN_UNG_NS" : "CHI_CONG_LAP");

            if (p.EmpId is > 0 && result.TryGetValue(p.EmpId.Value, out var directList))
            {
                var empAllocs = pAllocs?.Where(a => a.EmpId == p.EmpId.Value).ToList() ?? [];
                var invNos = string.Join(", ", empAllocs.Select(a => a.InvoiceNo).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
                var ordCodes = string.Join(", ", empAllocs.Select(a => a.OrderCode).Concat([p.OrdCode]).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
                var isLocked = p.Locked || empAllocs.Any(a => a.InvLocked);
                directList.Add(new InstallerDisbursementItem(
                    p.Id, p.No, p.Dir, p.PaidAt, p.Method, p.Amount,
                    catCode, catLabel,
                    string.IsNullOrWhiteSpace(p.Payee) ? (empArr.FirstOrDefault(e => e.Id == p.EmpId.Value).Name ?? "") : p.Payee,
                    !string.IsNullOrWhiteSpace(p.RefDoc) ? p.RefDoc : invNos,
                    ordCodes, invNos, p.Notes, p.CreatedBy, isLocked));
                continue;
            }

            if (p.EmpId is null && pAllocs is { Count: > 0 })
            {
                foreach (var grp in pAllocs.GroupBy(a => a.EmpId))
                {
                    if (!result.TryGetValue(grp.Key, out var allocList)) continue;
                    var invNos = string.Join(", ", grp.Select(a => a.InvoiceNo).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
                    var ordCodes = string.Join(", ", grp.Select(a => a.OrderCode).Concat([p.OrdCode]).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
                    var empName = empArr.FirstOrDefault(e => e.Id == grp.Key).Name ?? "";
                    allocList.Add(new InstallerDisbursementItem(
                        p.Id, p.No, p.Dir, p.PaidAt, p.Method, grp.Sum(a => a.AllocatedVnd),
                        catCode, catLabel,
                        string.IsNullOrWhiteSpace(p.Payee) ? empName : p.Payee,
                        !string.IsNullOrWhiteSpace(p.RefDoc) ? p.RefDoc : invNos,
                        ordCodes, invNos, p.Notes, p.CreatedBy, p.Locked || grp.Any(a => a.InvLocked)));
                }
                continue;
            }

            // Phiếu chi trực tiếp chưa gắn employee_id (VD: lập nhanh trên Sổ quỹ ghi đúng tên/mã Người lắp đặt và không phải chi NCC/KH/Sale)
            if (p.EmpId is null && p.SupId is null && p.CustId is null && p.SellerId is null)
            {
                long? matchedId = null;
                if (p.Dir == "OUT" && p.OrdId is > 0 && (p.CatTarget == "INSTALLER" || p.CatCode is "CHI_CONG_LAP" or "CHI_LUONG_THUONG"))
                {
                    matchedId = ResolveEmployeeByText(empArr, p.OrdEmpId, p.OrdInstaller, p.Payee, allowPartialCodeOrPrefix: true);
                }
                if (matchedId is null && (p.Dir == "OUT" || p.CatTarget == "INSTALLER" || p.CatCode == "THU_HOAN_UNG_NS"))
                {
                    matchedId = ResolveEmployeeByText(empArr, null, p.Payee, null, allowPartialCodeOrPrefix: false);
                    if (matchedId is null && !string.IsNullOrWhiteSpace(p.Payee))
                    {
                        foreach (var e in empArr)
                        {
                            if (!string.IsNullOrWhiteSpace(e.Code) && p.Payee.Contains(e.Code, StringComparison.OrdinalIgnoreCase))
                            {
                                matchedId = e.Id;
                                break;
                            }
                        }
                    }
                }

                if (matchedId is > 0 && result.TryGetValue(matchedId.Value, out var textMatchedList))
                {
                    textMatchedList.Add(new InstallerDisbursementItem(
                        p.Id, p.No, p.Dir, p.PaidAt, p.Method, p.Amount,
                        catCode, catLabel,
                        p.Payee, p.RefDoc, p.OrdCode, "", p.Notes, p.CreatedBy, p.Locked));
                }
            }
        }

        // 3. Bổ sung các khoản Cấn trừ trực tiếp (offset_vnd) hoặc Chốt tất toán = 0 trên chứng từ SERVICE (không qua phiếu Sổ quỹ) nếu có
        if (HasTable(c, "invoices"))
        {
            var hasOffset = invCols.Contains("offset_vnd");
            var settledSrvRows = Read(c, $@"
                SELECT i.id,
                       i.invoice_no,
                       i.amount_vnd,
                       {(hasOffset ? "COALESCE(i.offset_vnd,0)" : "0")},
                       i.status,
                       COALESCE(i.issued_at, ''),
                       COALESCE(i.notes, ''),
                       {(invCols.Contains("is_locked") ? "COALESCE(i.is_locked,0)" : "0")},
                       {(hasPayAllocs ? $"COALESCE((SELECT SUM(pa.allocated_vnd) FROM payment_allocations pa WHERE pa.invoice_id=i.id {(paCols.Contains("deleted_at") ? "AND pa.deleted_at IS NULL" : "")}), 0)" : "0")},
                       {(ordCols.Count > 0 ? "o.installer_employee_id, COALESCE(o.installer,''), COALESCE(o.code,'')" : "NULL, '', ''")}
                FROM invoices i
                {(ordCols.Count > 0 ? $"LEFT JOIN v7_orders o ON o.id = i.v7_order_id {(ordCols.Contains("deleted_at") ? "AND o.deleted_at IS NULL" : "")}" : "")}
                WHERE i.invoice_type = 'SERVICE'
                  AND COALESCE(i.status,'') <> 'VOID'
                  {(invCols.Contains("deleted_at") ? "AND i.deleted_at IS NULL" : "")}
                  AND ({(hasOffset ? "COALESCE(i.offset_vnd,0) > 0 OR " : "")} i.status = 'PAID')",
                r => (
                    InvId: r.GetInt64(0),
                    InvNo: Txt(r, 1),
                    Total: r.GetInt64(2),
                    Offset: r.GetInt64(3),
                    Status: Txt(r, 4),
                    IssuedAt: Txt(r, 5),
                    Notes: Txt(r, 6),
                    Locked: r.GetInt64(7) == 1,
                    AllocSum: r.GetInt64(8),
                    OrdEmpId: Opt(r, 9),
                    OrdInstaller: Txt(r, 10),
                    OrdCode: Txt(r, 11)));

            foreach (var sr in settledSrvRows)
            {
                var nonCashSettled = sr.Status == "PAID"
                    ? Math.Max(0, sr.Total - sr.AllocSum)
                    : Math.Max(0, sr.Offset);
                if (nonCashSettled <= 0) continue;

                var matchedEmp = ResolveEmployeeByText(empArr, sr.OrdEmpId, sr.OrdInstaller, sr.Notes, allowPartialCodeOrPrefix: true);
                if (matchedEmp is > 0 && result.TryGetValue(matchedEmp.Value, out var sList))
                {
                    var isOffset = sr.Offset > 0 && sr.Offset >= nonCashSettled;
                    var empName = empArr.FirstOrDefault(e => e.Id == matchedEmp.Value).Name ?? "";
                    sList.Add(new InstallerDisbursementItem(
                        PaymentId: -sr.InvId,
                        PaymentNo: isOffset ? $"CẤN-TRỪ ({sr.InvNo})" : $"CHỐT-0 ({sr.InvNo})",
                        Direction: "OUT",
                        PaidAt: sr.IssuedAt,
                        Method: isOffset ? "OFFSET" : "SETTLE",
                        AmountVnd: nonCashSettled,
                        CategoryCode: "CHI_CONG_LAP",
                        CategoryName: isOffset ? "Cấn trừ trực tiếp công lắp đặt" : "Tất toán chốt công nợ = 0",
                        PayeeName: empName,
                        ReferenceDoc: sr.InvNo,
                        LinkedOrderCodes: sr.OrdCode,
                        LinkedInvoiceNos: sr.InvNo,
                        Notes: sr.Notes,
                        CreatedByDisplay: "Kế toán",
                        IsLocked: sr.Locked));
                }
            }
        }

        foreach (var kv in result)
        {
            kv.Value.Sort((a, b) =>
            {
                var cmp = string.Compare(b.PaidAt, a.PaidAt, StringComparison.OrdinalIgnoreCase);
                return cmp != 0 ? cmp : b.PaymentId.CompareTo(a.PaymentId);
            });
        }

        return result;
    }

    public List<InstallerWorkLogItem> InstallerWorkLogs(long employeeId)
    {
        using var c = Open();
        var empName = Convert.ToString(Cell(c, "SELECT COALESCE(full_name, '') FROM employees WHERE id=$e", ("$e", employeeId))) ?? "";
        return Read(c, @"
            SELECT o.id,
                   COALESCE(o.code, ''),
                   COALESCE(o.order_kind, 'INSTALL'),
                   COALESCE(o.status, ''),
                   COALESCE(o.install_at, ''),
                   COALESCE(o.activated_at, ''),
                   COALESCE(o.completed_at, ''),
                   COALESCE(o.created_at, ''),
                   COALESCE(cu.code, ''),
                   COALESCE(cu.name, ''),
                   COALESCE(o.contact_name, ''),
                   COALESCE(o.install_address, ''),
                   COALESCE(l.product_id, o.product_id, 0),
                   COALESCE(p.sku, ''),
                   COALESCE(p.name, ''),
                   COALESCE(l.quantity, o.quantity, 1),
                   CASE WHEN l.id IS NOT NULL THEN COALESCE(l.imei, '') ELSE COALESCE(o.imei, '') END,
                   CASE WHEN l.id IS NOT NULL THEN COALESCE(l.plate_no, '') ELSE COALESCE(o.plate_no, '') END,
                   CASE WHEN l.id IS NOT NULL THEN COALESCE(l.vin_no, '') ELSE COALESCE(o.vin_no, '') END,
                   CASE
                       WHEN l.id IS NOT NULL THEN COALESCE(l.installer_fee_vnd, 0) * COALESCE(l.quantity, 1)
                       ELSE COALESCE(o.installer_fee_vnd, 0)
                   END,
                   COALESCE(o.notes, '')
            FROM v7_orders o
            LEFT JOIN customers cu ON cu.id = o.customer_id
            LEFT JOIN v7_order_lines l ON l.order_id = o.id AND l.deleted_at IS NULL
            LEFT JOIN products p ON p.id = COALESCE(l.product_id, o.product_id)
            WHERE o.deleted_at IS NULL
              AND o.status <> 'CANCELLED'
              AND COALESCE(o.order_kind, 'INSTALL') NOT IN ('RENEWAL', 'CONSIGNMENT')
              AND (o.installer_employee_id = $e OR (o.installer_employee_id IS NULL AND $ename <> '' AND LOWER(TRIM(COALESCE(o.installer, ''))) = LOWER(TRIM($ename))))
            ORDER BY o.id DESC, l.id ASC",
            r => new InstallerWorkLogItem(
                OrderId: r.GetInt64(0),
                OrderCode: Txt(r, 1),
                OrderKind: Txt(r, 2),
                OrderStatus: Txt(r, 3),
                InstallAt: Txt(r, 4),
                ActivatedAt: Txt(r, 5),
                CompletedAt: Txt(r, 6),
                CreatedAt: Txt(r, 7),
                CustomerCode: Txt(r, 8),
                CustomerName: Txt(r, 9),
                ContactName: Txt(r, 10),
                InstallAddress: Txt(r, 11),
                ProductId: r.GetInt64(12),
                ProductSku: Txt(r, 13),
                ProductName: Txt(r, 14),
                Quantity: r.GetInt64(15),
                Imei: Txt(r, 16),
                PlateNo: Txt(r, 17),
                VinNo: Txt(r, 18),
                InstallerFeeVnd: r.GetInt64(19),
                OrderNotes: Txt(r, 20)),
            ("$e", employeeId),
            ("$ename", empName.Trim()));
    }
    public Dictionary<long, long> InstallerRatesForEmployee(long employeeId)
    {
        using var c = Open();
        return Read(c, "SELECT product_id,install_rate_vnd FROM v7_installer_product_rates WHERE employee_id=$e AND deleted_at IS NULL",
            r => (P: r.GetInt64(0), Rate: r.GetInt64(1)), ("$e", employeeId)).ToDictionary(x => x.P, x => x.Rate);
    }
    public List<InstallerRate> InstallerRates()
    {
        using var c = Open();
        return Read(c, @"SELECT x.id,x.employee_id,e.code,e.full_name,x.product_id,p.sku||' · '||p.name,x.install_rate_vnd,x.effective_from
            FROM v7_installer_product_rates x JOIN employees e ON e.id=x.employee_id JOIN products p ON p.id=x.product_id
            WHERE x.deleted_at IS NULL AND e.deleted_at IS NULL AND p.deleted_at IS NULL ORDER BY e.full_name,p.sku",
            r => new InstallerRate(r.GetInt64(0), r.GetInt64(1), Txt(r, 2), Txt(r, 3), r.GetInt64(4), Txt(r, 5), r.GetInt64(6), Txt(r, 7)));
    }
    public List<PurchasePrice> PurchasePrices() { using var c = Open(); return Read(c, "SELECT x.id,x.supplier_group_id,g.name,x.product_id,p.sku||' · '||p.name,x.unit_cost_vnd,x.effective_from,COALESCE(x.renewal_cost_vnd,0) FROM v7_supplier_group_prices x JOIN supplier_groups g ON g.id=x.supplier_group_id JOIN products p ON p.id=x.product_id WHERE x.deleted_at IS NULL ORDER BY x.id DESC", r => new PurchasePrice(r.GetInt64(0), r.GetInt64(1), Txt(r, 2), r.GetInt64(3), Txt(r, 4), r.GetInt64(5), Txt(r, 6), r.GetInt64(7))); }
    public List<SalePrice> SalePrices() { using var c = Open(); return Read(c, "SELECT x.id,x.group_id,CASE WHEN pg.id IS NOT NULL THEN pg.name||' › '||g.name ELSE g.name END,x.product_id,p.sku||' · '||p.name,x.standard_price_vnd,x.installed_price_vnd,x.renewal_price_vnd,x.effective_from FROM v7_group_prices x JOIN customer_groups g ON g.id=x.group_id LEFT JOIN customer_groups pg ON pg.id=g.parent_id AND pg.deleted_at IS NULL JOIN products p ON p.id=x.product_id WHERE x.deleted_at IS NULL ORDER BY x.id DESC", r => new SalePrice(r.GetInt64(0), r.GetInt64(1), Txt(r, 2), r.GetInt64(3), Txt(r, 4), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7), Txt(r, 8))); }
    public List<Campaign> Campaigns() { using var c = Open(); return Read(c, "SELECT x.id,x.group_id,CASE WHEN pg.id IS NOT NULL THEN pg.name||' › '||g.name ELSE g.name END,x.name,x.discount_percent,x.start_date,x.end_date,x.is_active,COALESCE(x.description,'') FROM v7_group_campaigns x JOIN customer_groups g ON g.id=x.group_id LEFT JOIN customer_groups pg ON pg.id=g.parent_id AND pg.deleted_at IS NULL WHERE x.deleted_at IS NULL ORDER BY x.id DESC", r => new Campaign(r.GetInt64(0), r.GetInt64(1), Txt(r, 2), Txt(r, 3), r.GetInt32(4), Txt(r, 5), Txt(r, 6), r.GetInt64(7) == 1, Txt(r, 8))); }

    private static long? OptId(SqliteConnection c, string sql, params (string, object?)[] p)
    {
        var v = Cell(c, sql, p);
        return v is null || v is DBNull ? null : Convert.ToInt64(v);
    }

    public long SaveGroup(long actor, string type, long? id, string code, string name, long? parentId = null)
    {
        var table = type switch { "SUPPLIER" => "supplier_groups", "PRODUCT" => "product_groups", "CUSTOMER" => "customer_groups", "AREA" => "warehouse_areas", _ => throw new InvalidOperationException("Loại nhóm không hợp lệ.") };
        name = Required(name, "Tên nhóm");
        return Write(actor, c => {
            long? resolvedParent = null;
            if (type == "CUSTOMER" && parentId is > 0)
            {
                if (id.HasValue && id.Value == parentId.Value)
                    throw new InvalidOperationException("Nhóm khách hàng không thể nhận chính nó làm nhóm cha.");
                Exists(c, "customer_groups", parentId.Value);
                if (OptId(c, "SELECT parent_id FROM customer_groups WHERE id=$p AND deleted_at IS NULL", ("$p", parentId.Value)) is not null)
                    throw new InvalidOperationException("Vui lòng chọn một Nhóm khách hàng chính (nhóm gốc) làm nhóm cha.");
                if (id.HasValue && Num(c, "SELECT COUNT(*) FROM customer_groups WHERE parent_id=$id AND deleted_at IS NULL", ("$id", id.Value)) > 0)
                    throw new InvalidOperationException("Nhóm này đang chứa các nhóm con bên trong nên không thể chuyển thành nhóm con của nhóm khác.");
                resolvedParent = parentId.Value;
            }
            if (string.IsNullOrWhiteSpace(code))
            {
                if (id.HasValue)
                {
                    code = Convert.ToString(Cell(c, $"SELECT code FROM {table} WHERE id=$id", ("$id", id.Value))) ?? "";
                }
                if (string.IsNullOrWhiteSpace(code))
                {
                    var prefix = resolvedParent.HasValue
                        ? (Convert.ToString(Cell(c, "SELECT code FROM customer_groups WHERE id=$p", ("$p", resolvedParent.Value))) ?? "NHOM") + "-CON"
                        : "NHOM";
                    var seq = Num(c, $"SELECT COUNT(*)+1 FROM {table}");
                    code = $"{prefix}-{seq:D2}";
                    while (Num(c, $"SELECT COUNT(*) FROM {table} WHERE code=$c", ("$c", code)) > 0)
                    {
                        seq++;
                        code = $"{prefix}-{seq:D2}";
                    }
                }
            }
            else
            {
                code = Code(code);
            }
            long result;
            if (id.HasValue)
            {
                Exists(c, table, id.Value);
                if (type == "CUSTOMER")
                    Do(c, $"UPDATE {table} SET code=$code,name=$name,parent_id=$parent WHERE id=$id", ("$code", code), ("$name", name), ("$parent", resolvedParent), ("$id", id.Value));
                else
                    Do(c, $"UPDATE {table} SET code=$code,name=$name WHERE id=$id", ("$code", code), ("$name", name), ("$id", id.Value));
                result = id.Value;
            }
            else
            {
                if (type == "CUSTOMER")
                    Do(c, $"INSERT INTO {table}(code,name,parent_id) VALUES($code,$name,$parent)", ("$code", code), ("$name", name), ("$parent", resolvedParent));
                else
                    Do(c, $"INSERT INTO {table}(code,name) VALUES($code,$name)", ("$code", code), ("$name", name));
                result = Num(c, "SELECT last_insert_rowid()");
            }
            if (type == "SUPPLIER" && code != "DEFAULT" && Num(c, "SELECT COUNT(*) FROM suppliers WHERE group_id=$g AND deleted_at IS NULL", ("$g", result)) == 0)
            {
                var nextNo = Num(c, "SELECT COALESCE(MAX(id),0)+1 FROM suppliers");
                var supCode = $"NCC{nextNo:D5}";
                while (Num(c, "SELECT COUNT(*) FROM suppliers WHERE code=$c", ("$c", supCode)) > 0)
                {
                    nextNo++;
                    supCode = $"NCC{nextNo:D5}";
                }
                Do(c, "INSERT INTO suppliers(code,name,group_id,phone,tax_code) VALUES($c,$n,$g,'','')", ("$c", supCode), ("$n", name), ("$g", result));
            }
            Audit(c, actor, id.HasValue ? "UPDATE" : "CREATE", table.ToUpperInvariant(), result, code); return result;
        });
    }
    public void DeleteGroup(long actor, string type, long id)
    {
        var (table, child, foreign) = type switch { "SUPPLIER" => ("supplier_groups", "suppliers", "group_id"), "PRODUCT" => ("product_groups", "products", "group_id"), "CUSTOMER" => ("customer_groups", "customers", "group_id"), "AREA" => ("warehouse_areas", "warehouses", "area_id"), _ => throw new InvalidOperationException("Loại nhóm không hợp lệ.") };
        try
        {
            Write(actor, c => {
                Exists(c, table, id);
                var isMainDev = IsMainDeveloper(c, actor);
                if (type == "CUSTOMER")
                {
                    if (Num(c, "SELECT COUNT(*) FROM customer_groups WHERE parent_id=$id AND deleted_at IS NULL", ("$id", id)) > 0)
                        throw new InvalidOperationException("Nhóm đang chứa các nhóm con bên trong, không thể xóa.");
                    if (Num(c, "SELECT COUNT(*) FROM customers WHERE (group_id=$id OR sub_group_id=$id) AND deleted_at IS NULL", ("$id", id)) > 0)
                        throw new InvalidOperationException("Nhóm đang có khách hàng / đại lý trực thuộc, không thể xóa.");
                }
                else if (Num(c, $"SELECT COUNT(*) FROM {child} WHERE {foreign}=$id AND deleted_at IS NULL", ("$id", id)) > 0)
                {
                    throw new InvalidOperationException("Nhóm đang có dữ liệu, không thể xóa.");
                }

                if (isMainDev)
                {
                    if (type == "CUSTOMER")
                    {
                        Do(c, "UPDATE customers SET sub_group_id=NULL WHERE sub_group_id=$id", ("$id", id));
                        Do(c, "DELETE FROM v7_group_prices WHERE group_id=$id", ("$id", id));
                        Do(c, "DELETE FROM v7_group_campaigns WHERE group_id=$id", ("$id", id));
                        Do(c, "DELETE FROM customer_groups WHERE parent_id=$id AND deleted_at IS NOT NULL", ("$id", id));
                    }
                    else if (type == "SUPPLIER")
                    {
                        Do(c, "DELETE FROM v7_supplier_group_prices WHERE supplier_group_id=$id", ("$id", id));
                        Do(c, "DELETE FROM suppliers WHERE group_id=$id AND deleted_at IS NOT NULL", ("$id", id));
                    }
                    else if (type == "AREA")
                    {
                        Do(c, "UPDATE warehouses SET area_id=NULL WHERE area_id=$id AND deleted_at IS NOT NULL", ("$id", id));
                    }
                    Do(c, $"DELETE FROM {table} WHERE id=$id", ("$id", id));
                }
                else
                {
                    Do(c, $"UPDATE {table} SET deleted_at=CURRENT_TIMESTAMP WHERE id=$id AND deleted_at IS NULL", ("$id", id));
                    Audit(c, actor, "DELETE", table.ToUpperInvariant(), id, "");
                }
                return 0;
            });
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new InvalidOperationException("Nhóm đã phát sinh dữ liệu liên quan, không thể xóa cứng.", ex);
        }
    }
    public long SaveSupplier(
        long actor,
        long? id,
        string code,
        string name,
        long groupId,
        string phone,
        string tax,
        string address = "",
        string bankName = "",
        string bankAccountHolder = "",
        string bankAccountNumber = "")
    {
        code = Code(code);
        name = Required(name, "Tên NCC");
        var addr = (address ?? "").Trim();
        var bName = (bankName ?? "").Trim();
        var bHolder = (bankAccountHolder ?? "").Trim();
        var bNumber = (bankAccountNumber ?? "").Trim();
        return Write(actor, c => {
            Exists(c, "supplier_groups", groupId);
            long sid;
            if (id.HasValue)
            {
                Exists(c, "suppliers", id.Value);
                Do(c, @"UPDATE suppliers
                        SET code=$code, name=$name, group_id=$g, phone=$phone, tax_code=$tax,
                            address=$addr, bank_name=$bname, bank_account_holder=$bholder, bank_account_number=$bnum
                        WHERE id=$id",
                    ("$code", code), ("$name", name), ("$g", groupId),
                    ("$phone", (phone ?? "").Trim()), ("$tax", (tax ?? "").Trim()),
                    ("$addr", addr), ("$bname", bName), ("$bholder", bHolder), ("$bnum", bNumber),
                    ("$id", id.Value));
                sid = id.Value;
            }
            else
            {
                Do(c, @"INSERT INTO suppliers(code,name,group_id,phone,tax_code,address,bank_name,bank_account_holder,bank_account_number)
                        VALUES($code,$name,$g,$phone,$tax,$addr,$bname,$bholder,$bnum)",
                    ("$code", code), ("$name", name), ("$g", groupId),
                    ("$phone", (phone ?? "").Trim()), ("$tax", (tax ?? "").Trim()),
                    ("$addr", addr), ("$bname", bName), ("$bholder", bHolder), ("$bnum", bNumber));
                sid = Num(c, "SELECT last_insert_rowid()");
            }
            Audit(c, actor, id.HasValue ? "UPDATE" : "CREATE", "SUPPLIER", sid, code);
            return sid;
        });
    }
    public long SaveWarehouse(long actor, long? id, string code, string name, long areaId, string address)
    {
        code = Code(code); name = Required(name, "Tên kho"); return Write(actor, c => {
            Exists(c, "warehouse_areas", areaId); long wid;
            if (id.HasValue) { Exists(c, "warehouses", id.Value); Do(c, "UPDATE warehouses SET code=$code,name=$name,address=$address,area_id=$area,province=$province WHERE id=$id", ("$code", code), ("$name", name), ("$address", address.Trim()), ("$area", areaId), ("$province", Cell(c, "SELECT name FROM warehouse_areas WHERE id=$id", ("$id", areaId))), ("$id", id.Value)); wid = id.Value; }
            else
            {
                Do(c, "INSERT INTO warehouses(code,name,address,area_id,province) VALUES($code,$name,$address,$area,$province)", ("$code", code), ("$name", name), ("$address", address.Trim()), ("$area", areaId), ("$province", Cell(c, "SELECT name FROM warehouse_areas WHERE id=$id", ("$id", areaId)))); wid = Num(c, "SELECT last_insert_rowid()");
                Do(c, "INSERT OR IGNORE INTO warehouse_locations(warehouse_id,code,name) VALUES($w,'MAIN','Mặc định')", ("$w", wid));
            }
            Audit(c, actor, id.HasValue ? "UPDATE" : "CREATE", "WAREHOUSE", wid, code); return wid;
        });
    }
    public long SaveCustomer(long actor, long? id, string? code, string name, long groupId, string phone, string address, string sourceName = "", string representativeName = "", long? sellerId = null, long? subGroupId = null)
    {
        name = Required(name, "Tên khách hàng");
        var rep = (representativeName ?? "").Trim();
        return Write(actor, c => {
            Exists(c, "customer_groups", groupId);
            long resolvedMainGroupId = groupId;
            long? resolvedSubGroupId = subGroupId is > 0 ? subGroupId.Value : null;

            // If user selected a child group directly as groupId, normalize main group = parent_id and sub_group = groupId
            var mainGroupParent = OptId(c, "SELECT parent_id FROM customer_groups WHERE id=$g AND deleted_at IS NULL", ("$g", resolvedMainGroupId));
            if (mainGroupParent.HasValue)
            {
                resolvedSubGroupId = resolvedMainGroupId;
                resolvedMainGroupId = mainGroupParent.Value;
            }
            else if (resolvedSubGroupId.HasValue)
            {
                Exists(c, "customer_groups", resolvedSubGroupId.Value);
                var subParent = OptId(c, "SELECT parent_id FROM customer_groups WHERE id=$sg AND deleted_at IS NULL", ("$sg", resolvedSubGroupId.Value));
                if (!subParent.HasValue || subParent.Value != resolvedMainGroupId)
                {
                    resolvedSubGroupId = null;
                }
            }

            long? resolvedSellerId = sellerId is > 0 ? sellerId.Value : null;
            var srcText = (sourceName ?? "").Trim();
            if (resolvedSellerId.HasValue)
            {
                Exists(c, "v7_sellers", resolvedSellerId.Value);
                var sellerLabel = Convert.ToString(Cell(c, "SELECT code || ' — ' || full_name FROM v7_sellers WHERE id=$id", ("$id", resolvedSellerId.Value))) ?? "";
                if (!string.IsNullOrWhiteSpace(sellerLabel)) srcText = sellerLabel;
            }
            else if (!string.IsNullOrWhiteSpace(srcText))
            {
                var matchedSeller = Cell(c, "SELECT id FROM v7_sellers WHERE deleted_at IS NULL AND (code=$s OR full_name=$s OR (code || ' — ' || full_name)=$s OR $s LIKE '%' || code || '%' OR $s LIKE '%' || full_name || '%') LIMIT 1", ("$s", srcText));
                if (matchedSeller is not null) resolvedSellerId = Convert.ToInt64(matchedSeller);
            }

            long cid;
            string finalCode;
            if (id.HasValue)
            {
                Exists(c, "customers", id.Value);
                var existingCode = Convert.ToString(Cell(c, "SELECT code FROM customers WHERE id=$id", ("$id", id.Value))) ?? "";
                finalCode = string.IsNullOrWhiteSpace(code) ? existingCode : Code(code);
                Do(c, "UPDATE customers SET code=$code,name=$name,representative_name=$rep,group_id=$g,sub_group_id=$sg,phone=$phone,address=$address,source_name=$src,seller_id=$seller WHERE id=$id",
                    ("$code", finalCode), ("$name", name), ("$rep", rep), ("$g", resolvedMainGroupId), ("$sg", resolvedSubGroupId), ("$phone", (phone ?? "").Trim()), ("$address", (address ?? "").Trim()), ("$src", srcText), ("$seller", resolvedSellerId), ("$id", id.Value));
                cid = id.Value;
            }
            else
            {
                finalCode = NextCustomerCode(c);
                Do(c, "INSERT INTO customers(code,name,representative_name,group_id,sub_group_id,phone,address,source_name,seller_id) VALUES($code,$name,$rep,$g,$sg,$phone,$address,$src,$seller)",
                    ("$code", finalCode), ("$name", name), ("$rep", rep), ("$g", resolvedMainGroupId), ("$sg", resolvedSubGroupId), ("$phone", (phone ?? "").Trim()), ("$address", (address ?? "").Trim()), ("$src", srcText), ("$seller", resolvedSellerId));
                cid = Num(c, "SELECT last_insert_rowid()");
            }
            Audit(c, actor, id.HasValue ? "UPDATE" : "CREATE", "CUSTOMER", cid, finalCode);
            return cid;
        });
    }
    public long SaveSeller(long actor, long? id, string? code, string name, string phone, string department = "Sale Nội bộ (Kinh doanh)", long orderCommissionVnd = 100000, long renewalCommissionVnd = 50000, string notes = "")
    {
        name = Required(name, "Họ tên nhân viên bán hàng");
        department = string.IsNullOrWhiteSpace(department) ? "Sale Nội bộ (Kinh doanh)" : department.Trim();
        if (orderCommissionVnd < 0 || renewalCommissionVnd < 0)
            throw new InvalidOperationException("Định mức hoa hồng không được âm.");
        return Write(actor, c => {
            long sellerId;
            if (id.HasValue)
            {
                Exists(c, "v7_sellers", id.Value);
                var existingCode = Convert.ToString(Cell(c, "SELECT code FROM v7_sellers WHERE id=$id", ("$id", id.Value))) ?? "";
                var finalCode = string.IsNullOrWhiteSpace(code) ? existingCode : Code(code);
                Do(c, @"UPDATE v7_sellers SET code=$code,full_name=$name,phone=$phone,department=$dept,
                    order_commission_vnd=$oc,renewal_commission_vnd=$rc,notes=$notes WHERE id=$id",
                    ("$code", finalCode), ("$name", name), ("$phone", (phone ?? "").Trim()), ("$dept", department),
                    ("$oc", orderCommissionVnd), ("$rc", renewalCommissionVnd), ("$notes", (notes ?? "").Trim()), ("$id", id.Value));
                sellerId = id.Value;
                code = finalCode;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(code))
                {
                    var nextNo = Num(c, "SELECT COALESCE(MAX(id),0)+1 FROM v7_sellers");
                    while (Num(c, "SELECT COUNT(*) FROM v7_sellers WHERE code=$c", ("$c", $"SL{nextNo:D3}")) > 0) nextNo++;
                    code = $"SL{nextNo:D3}";
                }
                else
                {
                    code = Code(code);
                    if (Num(c, "SELECT COUNT(*) FROM v7_sellers WHERE code=$c", ("$c", code)) > 0)
                    {
                        var nextNo = Num(c, "SELECT COALESCE(MAX(id),0)+1 FROM v7_sellers");
                        while (Num(c, "SELECT COUNT(*) FROM v7_sellers WHERE code=$c", ("$c", $"SL{nextNo:D3}")) > 0) nextNo++;
                        code = $"SL{nextNo:D3}";
                    }
                }
                Do(c, @"INSERT INTO v7_sellers(code,full_name,phone,department,order_commission_vnd,renewal_commission_vnd,notes)
                    VALUES($code,$name,$phone,$dept,$oc,$rc,$notes)",
                    ("$code", code), ("$name", name), ("$phone", (phone ?? "").Trim()), ("$dept", department),
                    ("$oc", orderCommissionVnd), ("$rc", renewalCommissionVnd), ("$notes", (notes ?? "").Trim()));
                sellerId = Num(c, "SELECT last_insert_rowid()");
            }
            Audit(c, actor, id.HasValue ? "UPDATE" : "CREATE", "SELLER", sellerId, $"{code} - {name}");
            return sellerId;
        });
    }
    public long SaveInstaller(long actor, long? id, string code, string name, string phone, string department = "Kỹ thuật", Dictionary<long, long>? productRates = null)
    {
        name = Required(name, "Họ tên nhân sự lắp đặt");
        department = string.IsNullOrWhiteSpace(department) ? "Kỹ thuật" : department.Trim();
        return Write(actor, c => {
            long empId;
            if (id.HasValue)
            {
                Exists(c, "employees", id.Value);
                code = Code(code);
                Do(c, "UPDATE employees SET code=$code,full_name=$name,department=$dept,phone=$phone WHERE id=$id",
                    ("$code", code), ("$name", name), ("$dept", department), ("$phone", (phone ?? "").Trim()), ("$id", id.Value));
                empId = id.Value;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(code))
                {
                    var nextNo = Num(c, "SELECT COALESCE(MAX(id),0)+1 FROM employees");
                    while (Num(c, "SELECT COUNT(*) FROM employees WHERE code=$c", ("$c", $"KT{nextNo:D3}")) > 0) nextNo++;
                    code = $"KT{nextNo:D3}";
                }
                else
                {
                    code = Code(code);
                    if (Num(c, "SELECT COUNT(*) FROM employees WHERE code=$c", ("$c", code)) > 0)
                    {
                        var nextNo = Num(c, "SELECT COALESCE(MAX(id),0)+1 FROM employees");
                        while (Num(c, "SELECT COUNT(*) FROM employees WHERE code=$c", ("$c", $"KT{nextNo:D3}")) > 0) nextNo++;
                        code = $"KT{nextNo:D3}";
                    }
                }
                Do(c, "INSERT INTO employees(code,full_name,department,phone) VALUES($code,$name,$dept,$phone)",
                    ("$code", code), ("$name", name), ("$dept", department), ("$phone", (phone ?? "").Trim()));
                empId = Num(c, "SELECT last_insert_rowid()");
            }
            if (productRates is not null)
            {
                var today = DateTime.Today.ToString("yyyy-MM-dd");
                foreach (var (prodId, rate) in productRates)
                {
                    if (prodId <= 0 || rate < 0) continue;
                    Exists(c, "products", prodId);
                    Do(c, @"INSERT INTO v7_installer_product_rates(employee_id,product_id,install_rate_vnd,effective_from)
                        VALUES($e,$p,$r,$d)
                        ON CONFLICT(employee_id,product_id) DO UPDATE SET install_rate_vnd=excluded.install_rate_vnd,effective_from=excluded.effective_from,deleted_at=NULL,deleted_by=NULL",
                        ("$e", empId), ("$p", prodId), ("$r", rate), ("$d", today));
                }
            }
            Audit(c, actor, id.HasValue ? "UPDATE" : "CREATE", "INSTALLER", empId, $"{code} - {name}");
            return empId;
        });
    }
    public void SetInstallerRate(long actor, long employeeId, long productId, long rate, DateTime effective)
    {
        if (rate < 0) throw new InvalidOperationException("Đơn giá đi lắp không được âm.");
        var date = effective.ToString("yyyy-MM-dd");
        Write(actor, c => {
            Exists(c, "employees", employeeId); Exists(c, "products", productId);
            Do(c, @"INSERT INTO v7_installer_product_rates(employee_id,product_id,install_rate_vnd,effective_from)
                VALUES($e,$p,$r,$d)
                ON CONFLICT(employee_id,product_id) DO UPDATE SET install_rate_vnd=excluded.install_rate_vnd,effective_from=excluded.effective_from,deleted_at=NULL,deleted_by=NULL",
                ("$e", employeeId), ("$p", productId), ("$r", rate), ("$d", date));
            Audit(c, actor, "SET_INSTALLER_RATE", "INSTALLER_RATE", employeeId, $"product={productId}; rate={rate}"); return 0;
        });
    }
    public void UpdateInstallerRate(long actor, long id, long employeeId, long productId, long rate, DateTime effective)
    {
        if (rate < 0) throw new InvalidOperationException("Đơn giá đi lắp không được âm.");
        Write(actor, c => {
            Exists(c, "employees", employeeId); Exists(c, "products", productId);
            if (Num(c, "SELECT COUNT(*) FROM v7_installer_product_rates WHERE id=$id AND deleted_at IS NULL", ("$id", id)) == 0)
                throw new InvalidOperationException("Dòng đơn giá lắp đặt không tồn tại.");
            Do(c, "UPDATE v7_installer_product_rates SET employee_id=$e,product_id=$p,install_rate_vnd=$r,effective_from=$d WHERE id=$id",
                ("$e", employeeId), ("$p", productId), ("$r", rate), ("$d", effective.ToString("yyyy-MM-dd")), ("$id", id));
            Audit(c, actor, "UPDATE_INSTALLER_RATE", "INSTALLER_RATE", id, $"employee={employeeId};product={productId}"); return 0;
        });
    }
    public long QuoteInstallerRate(long employeeId, long productId)
    {
        using var c = Open();
        var val = Cell(c, "SELECT install_rate_vnd FROM v7_installer_product_rates WHERE employee_id=$e AND product_id=$p AND deleted_at IS NULL",
            ("$e", employeeId), ("$p", productId));
        if (val is not null) return Convert.ToInt64(val);
        return Num(c, "SELECT technical_fee_vnd FROM products WHERE id=$p", ("$p", productId));
    }
    public void DeleteEntity(long actor, string entity, long id)
    {
        var table = entity switch { "SUPPLIER" => "suppliers", "WAREHOUSE" => "warehouses", "CUSTOMER" => "customers", "INSTALLER" => "employees", "SELLER" => "v7_sellers", _ => throw new InvalidOperationException("Loại danh mục không hợp lệ.") };
        try
        {
            Write(actor, c => {
                Exists(c, table, id);
                if (IsMainDeveloper(c, actor))
                {
                    if (entity == "WAREHOUSE")
                    {
                        Do(c, "DELETE FROM user_warehouse_scopes WHERE warehouse_id=$id", ("$id", id));
                        Do(c, "DELETE FROM warehouse_locations WHERE warehouse_id=$id", ("$id", id));
                    }
                    else if (entity == "INSTALLER")
                    {
                        Do(c, "DELETE FROM v7_installer_product_rates WHERE employee_id=$id", ("$id", id));
                        Do(c, "UPDATE v7_orders SET installer_employee_id=NULL WHERE installer_employee_id=$id", ("$id", id));
                    }
                    else if (entity == "SELLER")
                    {
                        Do(c, "UPDATE customers SET seller_id=NULL WHERE seller_id=$id", ("$id", id));
                        Do(c, "UPDATE v7_orders SET seller_record_id=NULL WHERE seller_record_id=$id", ("$id", id));
                        Do(c, "UPDATE renewals SET seller_id=NULL WHERE seller_id=$id", ("$id", id));
                    }
                    Do(c, $"DELETE FROM {table} WHERE id=$id", ("$id", id));
                }
                else
                {
                    Do(c, $"UPDATE {table} SET deleted_at=CURRENT_TIMESTAMP WHERE id=$id AND deleted_at IS NULL", ("$id", id));
                    Audit(c, actor, "DELETE", entity, id, "Xóa danh mục chưa phát sinh chứng từ");
                }
                return 0;
            });
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new InvalidOperationException("Đối tượng đang có chứng từ / thiết bị gắn trực tiếp, không thể xóa cứng trước khi xóa các đơn/chứng từ liên quan.", ex);
        }
    }
    public void UpdateSupplierGroupPrice(long actor, long id, long groupId, long productId, long amount, DateTime effective, long renewalCost = 0)
    {
        if (amount < 0 || renewalCost < 0) throw new InvalidOperationException("Giá không được âm.");
        Write(actor, c => {
            Exists(c, "supplier_groups", groupId); Exists(c, "products", productId);
            if (Num(c, "SELECT COUNT(*) FROM v7_supplier_group_prices WHERE id=$id AND deleted_at IS NULL", ("$id", id)) == 0) throw new InvalidOperationException("Dòng giá nhập không tồn tại.");
            Do(c, "UPDATE v7_supplier_group_prices SET supplier_group_id=$g,product_id=$p,unit_cost_vnd=$v,renewal_cost_vnd=$rc,effective_from=$d WHERE id=$id",
                ("$g", groupId), ("$p", productId), ("$v", amount), ("$rc", renewalCost), ("$d", effective.ToString("yyyy-MM-dd")), ("$id", id));
            if (amount > 0) Do(c, "UPDATE products SET base_cost_vnd=$v WHERE id=$p", ("$v", amount), ("$p", productId));
            PropagateSiblingRenewalCostIfZero(c, groupId, productId, renewalCost);
            Audit(c, actor, "UPDATE_PRICE", "SUPPLIER_GROUP_PRICE", id, $"group={groupId};product={productId};renewal={renewalCost}"); return 0;
        });
    }
    public void UpdateCustomerGroupPrice(long actor, long id, long groupId, long productId, long standard, long installed, long renewal, DateTime effective)
    {
        if (standard < 0 || installed < 0 || renewal < 0) throw new InvalidOperationException("Giá không được âm.");
        Write(actor, c => {
            Exists(c, "customer_groups", groupId); Exists(c, "products", productId);
            if (Num(c, "SELECT COUNT(*) FROM v7_group_prices WHERE id=$id AND deleted_at IS NULL", ("$id", id)) == 0) throw new InvalidOperationException("Dòng giá bán không tồn tại.");
            Do(c, "UPDATE v7_group_prices SET group_id=$g,product_id=$p,standard_price_vnd=$s,installed_price_vnd=$i,renewal_price_vnd=$r,effective_from=$d WHERE id=$id",
                ("$g", groupId), ("$p", productId), ("$s", standard), ("$i", installed), ("$r", renewal), ("$d", effective.ToString("yyyy-MM-dd")), ("$id", id));
            if (renewal > 0) Do(c, "UPDATE products SET renewal_fee_vnd=$r WHERE id=$p", ("$r", renewal), ("$p", productId));
            Audit(c, actor, "UPDATE_PRICE", "CUSTOMER_GROUP_PRICE", id, $"group={groupId};product={productId}"); return 0;
        });
    }
    public void DeletePrice(long actor, string kind, long id)
    {
        var table = kind switch { "BUY" => "v7_supplier_group_prices", "SALE" => "v7_group_prices", "INSTALLER_RATE" => "v7_installer_product_rates", _ => throw new InvalidOperationException("Loại bảng giá không hợp lệ.") };
        Write(actor, c => {
            if (Num(c, $"SELECT COUNT(*) FROM {table} WHERE id=$id AND deleted_at IS NULL", ("$id", id)) == 0) throw new InvalidOperationException("Bảng giá không tồn tại.");
            if (IsMainDeveloper(c, actor))
            {
                Do(c, $"DELETE FROM {table} WHERE id=$id", ("$id", id));
            }
            else
            {
                Do(c, $"UPDATE {table} SET deleted_at=CURRENT_TIMESTAMP WHERE id=$id AND deleted_at IS NULL", ("$id", id));
                Audit(c, actor, "DELETE_PRICE", kind, id, "Bảng giá");
            }
            return 0;
        });
    }
    public long SaveCampaign(long actor, long? id, long groupId, string name, int discount, DateTime from, DateTime to)
    {
        name = Required(name, "Chương trình");
        if (discount < 0 || discount > 100 || from.Date > to.Date) throw new InvalidOperationException("Ưu đãi hoặc ngày hiệu lực không hợp lệ.");
        return Write(actor, c => {
            Exists(c, "customer_groups", groupId);
            if (id.HasValue)
            {
                if (Num(c, "SELECT COUNT(*) FROM v7_group_campaigns WHERE id=$id AND deleted_at IS NULL", ("$id", id.Value)) == 0) throw new InvalidOperationException("Chương trình không tồn tại.");
                Do(c, "UPDATE v7_group_campaigns SET group_id=$g,name=$n,discount_percent=$v,start_date=$f,end_date=$t WHERE id=$id",
                    ("$g", groupId), ("$n", name), ("$v", discount), ("$f", from.ToString("yyyy-MM-dd")), ("$t", to.ToString("yyyy-MM-dd")), ("$id", id.Value));
                Audit(c, actor, "UPDATE", "CAMPAIGN", id.Value, name); return id.Value;
            }
            Do(c, "INSERT INTO v7_group_campaigns(group_id,name,discount_percent,start_date,end_date) VALUES($g,$n,$v,$f,$t)",
                ("$g", groupId), ("$n", name), ("$v", discount), ("$f", from.ToString("yyyy-MM-dd")), ("$t", to.ToString("yyyy-MM-dd")));
            var created = Num(c, "SELECT last_insert_rowid()"); Audit(c, actor, "CREATE", "CAMPAIGN", created, name); return created;
        });
    }
    public void DeleteCampaign(long actor, long id)
    {
        Write(actor, c => {
            if (Num(c, "SELECT COUNT(*) FROM v7_group_campaigns WHERE id=$id AND deleted_at IS NULL", ("$id", id)) == 0) throw new InvalidOperationException("Chương trình không tồn tại.");
            if (IsMainDeveloper(c, actor))
            {
                Do(c, "DELETE FROM v7_group_campaigns WHERE id=$id", ("$id", id));
            }
            else
            {
                Do(c, "UPDATE v7_group_campaigns SET deleted_at=CURRENT_TIMESTAMP WHERE id=$id AND deleted_at IS NULL", ("$id", id));
                Audit(c, actor, "DELETE", "CAMPAIGN", id, "");
            }
            return 0;
        });
    }
    private static void PropagateSiblingRenewalCostIfZero(SqliteConnection c, long groupId, long productId, long renewalCost)
    {
        if (renewalCost <= 0) return;
        var sku = (Convert.ToString(Cell(c, "SELECT sku FROM products WHERE id=$p", ("$p", productId))) ?? "").Trim().ToUpperInvariant();
        string[] siblings = sku switch
        {
            "SP000019" or "DX00002" or "DX00026" or "DX00022" => ["SP000019", "DX00002", "DX00026"],
            "SP000012" or "CAM4CH" or "DX00018" => ["SP000012", "CAM4CH"],
            _ => []
        };
        foreach (var sib in siblings)
        {
            Do(c, @"
                UPDATE v7_supplier_group_prices
                SET renewal_cost_vnd = $rc
                WHERE supplier_group_id = $g
                  AND deleted_at IS NULL
                  AND COALESCE(renewal_cost_vnd, 0) = 0
                  AND product_id IN (SELECT id FROM products WHERE UPPER(sku) = $sib AND deleted_at IS NULL)",
                ("$rc", renewalCost), ("$g", groupId), ("$sib", sib));
        }
    }

    public void SetSupplierGroupPrice(long actor, long groupId, long productId, long amount, DateTime effective, long renewalCost = 0)
    {
        if (amount < 0 || renewalCost < 0) throw new InvalidOperationException("Giá không được âm."); var date = effective.ToString("yyyy-MM-dd"); Write(actor, c => {
            Exists(c, "supplier_groups", groupId); Exists(c, "products", productId);
            Do(c, "INSERT INTO v7_supplier_group_prices(supplier_group_id,product_id,unit_cost_vnd,renewal_cost_vnd,effective_from) VALUES($g,$p,$v,$rc,$d) ON CONFLICT(supplier_group_id,product_id,effective_from) DO UPDATE SET unit_cost_vnd=excluded.unit_cost_vnd,renewal_cost_vnd=excluded.renewal_cost_vnd,deleted_at=NULL,deleted_by=NULL", ("$g", groupId), ("$p", productId), ("$v", amount), ("$rc", renewalCost), ("$d", date));
            if (amount > 0) Do(c, "UPDATE products SET base_cost_vnd=$v WHERE id=$p", ("$v", amount), ("$p", productId));
            PropagateSiblingRenewalCostIfZero(c, groupId, productId, renewalCost);
            Audit(c, actor, "SET_PRICE", "SUPPLIER_GROUP", groupId, $"product={productId}; from={date}; renewal={renewalCost}"); return 0;
        });
    }

    public GroupPriceResolver.RenewalSupplierCostQuote QuoteSupplierRenewal(
        long customerId,
        long productId,
        int durationMonths = 12,
        DateTime? baseExpiry = null,
        DateTime? customTargetExpiry = null,
        DateTime? at = null,
        long? stockUnitId = null,
        long? explicitSupplierId = null)
    {
        using var c = Open();
        return GroupPriceResolver.ResolveRenewalSupplierAndCost(
            c, null, customerId, productId, durationMonths, baseExpiry, customTargetExpiry, at, stockUnitId, explicitSupplierId);
    }
    public void SetCustomerGroupPrice(long actor, long groupId, long productId, long standard, long installed, long renewal, DateTime effective)
    {
        if (standard < 0 || installed < 0 || renewal < 0) throw new InvalidOperationException("Giá không được âm."); var date = effective.ToString("yyyy-MM-dd"); Write(actor, c => {
            Exists(c, "customer_groups", groupId); Exists(c, "products", productId);
            Do(c, "INSERT INTO v7_group_prices(group_id,product_id,standard_price_vnd,installed_price_vnd,renewal_price_vnd,effective_from) VALUES($g,$p,$s,$i,$r,$d) ON CONFLICT(group_id,product_id,effective_from) DO UPDATE SET standard_price_vnd=excluded.standard_price_vnd,installed_price_vnd=excluded.installed_price_vnd,renewal_price_vnd=excluded.renewal_price_vnd,deleted_at=NULL,deleted_by=NULL", ("$g", groupId), ("$p", productId), ("$s", standard), ("$i", installed), ("$r", renewal), ("$d", date));
            if (renewal > 0) Do(c, "UPDATE products SET renewal_fee_vnd=$r WHERE id=$p", ("$r", renewal), ("$p", productId));
            Audit(c, actor, "SET_PRICE", "CUSTOMER_GROUP", groupId, $"product={productId}; from={date}"); return 0;
        });
    }
    public long QuotePurchase(long supplierId, long productId, DateTime? at = null)
    {
        using var c = Open(); var day = (at ?? DateTime.Today).ToString("yyyy-MM-dd");
        var isReturnSup = Convert.ToInt64(Cell(c, """
            SELECT COUNT(*) FROM suppliers s LEFT JOIN supplier_groups sg ON sg.id=s.group_id
            WHERE s.id=$s AND (UPPER(COALESCE(sg.code,''))='HOANTRA' OR LOWER(COALESCE(s.name,'')) LIKE '%hoàn trả%' OR LOWER(COALESCE(sg.name,'')) LIKE '%hoàn trả%')
            """, ("$s", supplierId)) ?? 0L) > 0;
        if (isReturnSup) return 0;
        var value = Cell(c, """
            SELECT gp.unit_cost_vnd FROM suppliers s
            JOIN v7_supplier_group_prices gp ON gp.supplier_group_id=s.group_id
            WHERE s.id=$s AND s.deleted_at IS NULL AND gp.deleted_at IS NULL AND gp.product_id=$p AND gp.effective_from<=$d
              AND (gp.effective_to IS NULL OR gp.effective_to>=$d)
            ORDER BY gp.effective_from DESC,gp.id DESC LIMIT 1
            """, ("$s", supplierId), ("$p", productId), ("$d", day));
        return value is null ? throw new InvalidOperationException("NCC chưa có giá nhập hiệu lực cho sản phẩm này.") : Convert.ToInt64(value);
    }
    public PriceQuote QuoteSale(long customerId, long productId, string priceType = "STANDARD", DateTime? at = null)
    {
        if (priceType is not ("STANDARD" or "INSTALLED" or "RENEWAL")) throw new InvalidOperationException("Loại giá không hợp lệ.");
        using var c = Open();
        var effectiveAt = at ?? VnDateTimeHelper.TodayVn;
        var day = effectiveAt.ToString("yyyy-MM-dd");

        string sku;
        long mainGroup;
        using (var q = Cmd(c, """
            SELECT p.sku, c.group_id
            FROM customers c
            JOIN products p ON p.id=$p
            WHERE c.id=$c AND c.is_active=1 AND c.deleted_at IS NULL AND p.is_active=1 AND p.deleted_at IS NULL
            """, ("$c", customerId), ("$p", productId)))
        using (var r = q.ExecuteReader())
        {
            if (!r.Read()) throw new InvalidOperationException("Khách hàng hoặc sản phẩm không tồn tại / đã ngừng hoạt động.");
            sku = r.GetString(0);
            mainGroup = r.GetInt64(1);
        }

        if (priceType == "RENEWAL")
        {
            var renPrice = GroupPriceResolver.ResolveRenewalPrice(c, null, customerId, productId, effectiveAt);
            if (renPrice <= 0) throw new InvalidOperationException("Chưa có giá gia hạn hiệu lực theo nhóm hoặc khai báo trên sản phẩm.");
            return new PriceQuote(mainGroup, productId, sku, renPrice, renPrice, 0, null, null, day);
        }

        var resolved = GroupPriceResolver.ResolveOrderPrice(c, null, customerId, productId, priceType, effectiveAt);
        if (resolved.BasePriceVnd <= 0)
            throw new InvalidOperationException("Khách hàng chưa có bảng giá hiệu lực theo nhóm và sản phẩm chưa khai báo giá bán gốc.");
        return new PriceQuote(resolved.MatchedGroupId ?? mainGroup, productId, sku, resolved.BasePriceVnd, resolved.FinalPriceVnd, resolved.DiscountPercent, resolved.CampaignId, resolved.CampaignName, day);
    }
}
