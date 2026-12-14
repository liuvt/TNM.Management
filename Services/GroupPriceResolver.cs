using Microsoft.Data.Sqlite;

namespace TNM.Management.Services;

/// <summary>
/// Bộ định giá phân cấp chuẩn thống nhất cho Đơn hàng (SO) và Đơn gia hạn (Renewal):
/// 1. Nhóm con / Nhóm riêng của HTX (customers.sub_group_id)
/// 2. Nhóm cha của nhóm con (sub_group.parent_id) -> Nhóm chính (customers.group_id) -> Nhóm cha của nhóm chính (main_group.parent_id)
/// 3. Giá sản phẩm khai báo gốc tại Danh mục Sản phẩm (products: standard_price_vnd / install_fee_vnd / renewal_fee_vnd)
/// Tuyệt đối KHÔNG lấy chéo giá của nhóm khách hàng khác khi nhóm hiện tại và nhóm cha không khai báo.
/// </summary>
public static class GroupPriceResolver
{
    public sealed record ResolvedPrice(
        long BasePriceVnd,
        int DiscountPercent,
        long FinalPriceVnd,
        long? MatchedGroupId,
        long? CampaignId,
        string? CampaignName,
        string SourceTier);

    private static string[] GetPairedRenewalSkus(string productSku) =>
        (productSku ?? "").Trim().ToUpperInvariant() switch
        {
            "SP000001" => ["DX00019", "DX00025", "DX00017"],
            "SP000005" => ["DX00020"],
            "SP000006" => ["DX00021"],
            "SP000019" or "DX00002" or "DX00026" => ["DX00022"],
            "SP000012" or "CAM4CH" => ["DX00018"],
            _ => []
        };

    public static List<long> GetCustomerGroupChain(SqliteConnection c, SqliteTransaction? tx, long customerId)
    {
        var chain = new List<long>(4);
        using var cmd = Cmd(c, tx, @"
            SELECT c.sub_group_id,
                   sg.parent_id AS sub_parent_id,
                   c.group_id,
                   mg.parent_id AS main_parent_id
            FROM customers c
            LEFT JOIN customer_groups sg ON sg.id = c.sub_group_id AND sg.deleted_at IS NULL
            LEFT JOIN customer_groups mg ON mg.id = c.group_id AND mg.deleted_at IS NULL
            WHERE c.id = $c AND c.deleted_at IS NULL",
            ("$c", customerId));
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return chain;

        void AddIfValid(int ordinal)
        {
            if (r.IsDBNull(ordinal)) return;
            var gid = r.GetInt64(ordinal);
            if (gid > 0 && !chain.Contains(gid))
                chain.Add(gid);
        }

        // Thứ tự nghiêm ngặt: Nhóm con HTX -> Nhóm cha của nhóm con -> Nhóm chính -> Nhóm cha của nhóm chính
        AddIfValid(0);
        AddIfValid(1);
        AddIfValid(2);
        AddIfValid(3);
        return chain;
    }

    public static ResolvedPrice ResolveOrderPrice(
        SqliteConnection c,
        SqliteTransaction? tx,
        long customerId,
        long productId,
        string priceMode = "INSTALLED",
        DateTime? atVn = null)
    {
        var day = (atVn ?? VnDateTimeHelper.TodayVn).ToString("yyyy-MM-dd");
        var chain = GetCustomerGroupChain(c, tx, customerId);

        long basePrice = 0;
        long? matchedGroup = null;
        string tier = "PRODUCT_DECLARED";

        for (int idx = 0; idx < chain.Count; idx++)
        {
            var gid = chain[idx];
            using var q = Cmd(c, tx, @"
                SELECT standard_price_vnd, installed_price_vnd, renewal_price_vnd
                FROM v7_group_prices
                WHERE group_id = $g
                  AND product_id = $p
                  AND deleted_at IS NULL
                  AND effective_from <= $d
                  AND (effective_to IS NULL OR effective_to >= $d)
                ORDER BY effective_from DESC, id DESC
                LIMIT 1",
                ("$g", gid), ("$p", productId), ("$d", day));
            using var r = q.ExecuteReader();
            if (r.Read())
            {
                var std = r.GetInt64(0);
                var inst = r.GetInt64(1);
                var ren = r.GetInt64(2);
                var candidate = priceMode == "STANDARD"
                    ? (std > 0 ? std : inst > 0 ? inst : ren)
                    : priceMode == "RENEWAL"
                        ? (ren > 0 ? ren : std > 0 ? std : inst)
                        : (inst > 0 ? inst : std > 0 ? std : ren);
                if (candidate > 0)
                {
                    basePrice = candidate;
                    matchedGroup = gid;
                    tier = idx == 0 ? "CHILD_GROUP" : "PARENT_GROUP";
                    break;
                }
            }
        }

        // Nếu cả Nhóm con lẫn Nhóm cha đều không có -> lấy Giá sản phẩm khai báo trên bảng products
        if (basePrice <= 0)
        {
            basePrice = LookupDeclaredProductOrderPrice(c, tx, productId, priceMode);
            tier = "PRODUCT_DECLARED";
        }

        // Kiểm tra chiến dịch chiết khấu theo đúng phân cấp nhóm của khách hàng
        int discount = 0;
        long? campId = null;
        string? campName = null;
        foreach (var gid in chain)
        {
            using var cp = Cmd(c, tx, @"
                SELECT id, name, discount_percent
                FROM v7_group_campaigns
                WHERE group_id = $g
                  AND is_active = 1
                  AND deleted_at IS NULL
                  AND start_date <= $d
                  AND end_date >= $d
                ORDER BY discount_percent DESC, id ASC
                LIMIT 1",
                ("$g", gid), ("$d", day));
            using var cr = cp.ExecuteReader();
            if (cr.Read())
            {
                campId = cr.GetInt64(0);
                campName = cr.GetString(1);
                discount = cr.GetInt32(2);
                break;
            }
        }

        var finalPrice = (long)((decimal)basePrice * (100 - discount) / 100m);
        return new ResolvedPrice(basePrice, discount, finalPrice, matchedGroup, campId, campName, tier);
    }

    public static long RoundToThousand(decimal raw)
    {
        if (raw <= 0m) return 0;
        return (long)(Math.Round(raw / 1000m, MidpointRounding.AwayFromZero) * 1000m);
    }

    public static decimal ComputeEffectiveRenewalMonths(int durationMonths, DateTime? baseExpiry, DateTime? customTargetExpiry)
    {
        if (customTargetExpiry.HasValue && baseExpiry.HasValue)
        {
            var start = baseExpiry.Value.Date;
            var end = customTargetExpiry.Value.Date;
            if (end <= start) return 1m;
            var exactMonths = (end.Year - start.Year) * 12 + (end.Month - start.Month);
            if (exactMonths > 0 && (end.Day == start.Day || (start.Day > 28 && end.Day == DateTime.DaysInMonth(end.Year, end.Month))))
                return exactMonths;
            var days = (decimal)(end - start).TotalDays;
            return Math.Max(0.5m, days / 30.4375m);
        }
        return durationMonths > 0 ? durationMonths : 12m;
    }

    /// <summary>
    /// Tính chuẩn đơn giá bán theo thời hạn cho Đơn lắp đặt (hỗ trợ gói nhiều năm 24T/36T hoặc 6T) và Đơn thương mại (STANDARD).
    /// </summary>
    public static long ResolveOrderUnitPriceForDuration(
        SqliteConnection c,
        SqliteTransaction? tx,
        long customerId,
        long productId,
        string priceMode = "INSTALLED",
        long durationMonths = 12,
        DateTime? atVn = null)
    {
        var baseQuote = ResolveOrderPrice(c, tx, customerId, productId, priceMode, atVn);
        if (priceMode == "STANDARD" || durationMonths <= 0 || durationMonths == 12)
            return baseQuote.FinalPriceVnd;

        var isSubDevice = Scalar(c, tx, "SELECT CASE WHEN is_serialized=1 OR renewal_fee_vnd>0 THEN 1 ELSE 0 END FROM products WHERE id=$p", ("$p", productId)) == 1;
        if (!isSubDevice)
            return baseQuote.FinalPriceVnd;

        var annualRenewal = ResolveRenewalPrice(c, tx, customerId, productId, atVn);
        if (annualRenewal <= 0)
            return baseQuote.FinalPriceVnd;

        if (durationMonths > 12)
        {
            var extraMonths = durationMonths - 12;
            var extraFee = RoundToThousand(annualRenewal * extraMonths / 12m);
            return baseQuote.FinalPriceVnd + extraFee;
        }
        else // Ví dụ gói 6 tháng khi lắp đặt: lấy giá thương mại + tỷ lệ phí thuê bao (hoặc giảm trừ nửa năm phí gia hạn)
        {
            var stdQuote = ResolveOrderPrice(c, tx, customerId, productId, "STANDARD", atVn).FinalPriceVnd;
            var reducedFee = RoundToThousand(annualRenewal * (12 - durationMonths) / 12m);
            var candidate = baseQuote.FinalPriceVnd - reducedFee;
            return Math.Max(stdQuote > 0 ? stdQuote : baseQuote.FinalPriceVnd / 2, candidate);
        }
    }

    /// <summary>
    /// Tính chuẩn giá gia hạn theo gói tháng (1T / 3T / 6T / 12T / 24T) hoặc đánh mốc thời gian cụ thể.
    /// </summary>
    public static long ResolveRenewalPriceForDuration(
        SqliteConnection c,
        SqliteTransaction? tx,
        long customerId,
        long productId,
        int durationMonths = 12,
        DateTime? baseExpiry = null,
        DateTime? customTargetExpiry = null,
        DateTime? atVn = null)
    {
        var annual = ResolveRenewalPrice(c, tx, customerId, productId, atVn);
        if (annual <= 0) return 0;

        var effMonths = ComputeEffectiveRenewalMonths(durationMonths, baseExpiry, customTargetExpiry);
        if (effMonths == 12m) return annual;
        if (effMonths == 24m) return annual * 2;
        if (effMonths == 36m) return annual * 3;
        return Math.Max(1000, RoundToThousand(annual * effMonths / 12m));
    }

    public sealed record RenewalSupplierCostQuote(
        long? SupplierId,
        string SupplierName,
        long AnnualCostVnd,
        long TotalCostVnd);

    private static string[] GetSiblingDeviceSkus(string productSku) =>
        (productSku ?? "").Trim().ToUpperInvariant() switch
        {
            "SP000019" or "DX00002" or "DX00026" => ["SP000019", "DX00002", "DX00026"],
            "SP000012" or "CAM4CH" => ["SP000012", "CAM4CH"],
            _ => []
        };

    private static bool IsInternalReturnSupplier(SqliteConnection c, SqliteTransaction? tx, long supplierId)
    {
        if (supplierId <= 0) return true;
        return Scalar(c, tx, @"
            SELECT COUNT(*)
            FROM suppliers s
            LEFT JOIN supplier_groups sg ON sg.id = s.group_id
            WHERE s.id = $s
              AND (UPPER(COALESCE(sg.code,'')) = 'HOANTRA'
                   OR LOWER(COALESCE(s.name,'')) LIKE '%hoàn trả%'
                   OR LOWER(COALESCE(sg.name,'')) LIKE '%hoàn trả%')",
            ("$s", supplierId)) > 0;
    }

    private static long LookupSupplierGroupRenewalCost(
        SqliteConnection c,
        SqliteTransaction? tx,
        long? supplierGroupId,
        long targetProductId,
        string day)
    {
        var hasRenCol = false;
        using (var ti = Cmd(c, tx, "PRAGMA table_info(v7_supplier_group_prices)"))
        using (var tr = ti.ExecuteReader())
        {
            while (tr.Read())
            {
                if (string.Equals(tr.GetString(1), "renewal_cost_vnd", StringComparison.OrdinalIgnoreCase))
                {
                    hasRenCol = true;
                    break;
                }
            }
        }
        if (!hasRenCol) return 0;

        if (supplierGroupId is > 0)
        {
            var exact = Scalar(c, tx, @"
                SELECT COALESCE((
                    SELECT gp.renewal_cost_vnd
                    FROM v7_supplier_group_prices gp
                    WHERE gp.supplier_group_id = $sg
                      AND gp.product_id = $p
                      AND gp.deleted_at IS NULL
                      AND gp.renewal_cost_vnd > 0
                      AND gp.effective_from <= $d
                      AND (gp.effective_to IS NULL OR gp.effective_to >= $d)
                    ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1
                ), (
                    SELECT gp2.renewal_cost_vnd
                    FROM v7_supplier_group_prices gp2
                    WHERE gp2.supplier_group_id = $sg
                      AND gp2.product_id = $p
                      AND gp2.deleted_at IS NULL
                      AND gp2.renewal_cost_vnd > 0
                      AND (gp2.effective_to IS NULL OR gp2.effective_to >= $d)
                    ORDER BY gp2.effective_from ASC, gp2.id DESC LIMIT 1
                ), 0)",
                ("$sg", supplierGroupId.Value), ("$p", targetProductId), ("$d", day));
            if (exact > 0) return exact;
        }

        return Scalar(c, tx, @"
            SELECT COALESCE((
                SELECT gp.renewal_cost_vnd
                FROM v7_supplier_group_prices gp
                LEFT JOIN supplier_groups sg ON sg.id = gp.supplier_group_id
                WHERE gp.product_id = $p
                  AND gp.deleted_at IS NULL
                  AND gp.renewal_cost_vnd > 0
                  AND UPPER(COALESCE(sg.code,'')) <> 'HOANTRA'
                  AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%'
                  AND gp.effective_from <= $d
                  AND (gp.effective_to IS NULL OR gp.effective_to >= $d)
                ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1
            ), (
                SELECT gp2.renewal_cost_vnd
                FROM v7_supplier_group_prices gp2
                LEFT JOIN supplier_groups sg2 ON sg2.id = gp2.supplier_group_id
                WHERE gp2.product_id = $p
                  AND gp2.deleted_at IS NULL
                  AND gp2.renewal_cost_vnd > 0
                  AND UPPER(COALESCE(sg2.code,'')) <> 'HOANTRA'
                  AND LOWER(COALESCE(sg2.name,'')) NOT LIKE '%hoàn trả%'
                  AND (gp2.effective_to IS NULL OR gp2.effective_to >= $d)
                ORDER BY gp2.effective_from ASC, gp2.id DESC LIMIT 1
            ), 0)",
            ("$p", targetProductId), ("$d", day));
    }

    /// <summary>
    /// Xác định Nhà cung cấp dịch vụ và Giá vốn gia hạn trả NCC (hỗ trợ cả cột renewal_cost_vnd mới trên dòng thiết bị chính lẫn mã dịch vụ cũ).
    /// Tuyệt đối loại trừ nguồn nội bộ Thiết bị hoàn trả (HOANTRA).
    /// </summary>
    public static RenewalSupplierCostQuote ResolveRenewalSupplierAndCost(
        SqliteConnection c,
        SqliteTransaction? tx,
        long customerId,
        long productId,
        int durationMonths = 12,
        DateTime? baseExpiry = null,
        DateTime? customTargetExpiry = null,
        DateTime? atVn = null,
        long? stockUnitId = null,
        long? explicitSupplierId = null)
    {
        var day = (atVn ?? VnDateTimeHelper.TodayVn).ToString("yyyy-MM-dd");
        var chain = GetCustomerGroupChain(c, tx, customerId);
        string sku = "";
        using (var pq = Cmd(c, tx, "SELECT COALESCE(sku,'') FROM products WHERE id=$p", ("$p", productId)))
        {
            sku = pq.ExecuteScalar()?.ToString() ?? "";
        }

        var pairedSkus = GetPairedRenewalSkus(sku);
        var siblingSkus = GetSiblingDeviceSkus(sku);

        // 1. Xác định Nhà cung cấp dịch vụ (ưu tiên explicitSupplierId -> stock_units.supplier_id -> NCC theo bảng giá sản phẩm)
        long? resolvedSupplierId = null;
        long? resolvedSupGroupId = null;
        string resolvedSupplierName = "";

        void TryLoadSupplier(long candidateSupId)
        {
            if (candidateSupId <= 0 || IsInternalReturnSupplier(c, tx, candidateSupId)) return;
            using var sq = Cmd(c, tx, "SELECT id, group_id, name FROM suppliers WHERE id=$s AND deleted_at IS NULL", ("$s", candidateSupId));
            using var sr = sq.ExecuteReader();
            if (sr.Read())
            {
                resolvedSupplierId = sr.GetInt64(0);
                resolvedSupGroupId = sr.IsDBNull(1) ? null : sr.GetInt64(1);
                resolvedSupplierName = sr.IsDBNull(2) ? "" : sr.GetString(2);
            }
        }

        if (explicitSupplierId is > 0)
        {
            if (IsInternalReturnSupplier(c, tx, explicitSupplierId.Value))
                return new RenewalSupplierCostQuote(null, "", 0, 0);
            TryLoadSupplier(explicitSupplierId.Value);
        }

        if (resolvedSupplierId is null && stockUnitId is > 0)
        {
            var suSup = Scalar(c, tx, "SELECT COALESCE(supplier_id, 0) FROM stock_units WHERE id=$u", ("$u", stockUnitId.Value));
            if (suSup > 0)
                TryLoadSupplier(suSup);
            if (resolvedSupplierId is null)
            {
                var lineSup = Scalar(c, tx, @"
                    SELECT COALESCE((
                        SELECT l.supplier_id
                        FROM v7_order_lines l
                        WHERE l.stock_unit_id = $u
                          AND COALESCE(l.supplier_id, 0) > 0
                          AND l.deleted_at IS NULL
                        ORDER BY l.id DESC LIMIT 1
                    ), 0)", ("$u", stockUnitId.Value));
                if (lineSup > 0)
                    TryLoadSupplier(lineSup);
            }
        }

        if (resolvedSupplierId is null)
        {
            var candidateProdIds = new List<long> { productId };
            foreach (var extraSku in siblingSkus.Concat(pairedSkus))
            {
                var pid = Scalar(c, tx, "SELECT COALESCE((SELECT id FROM products WHERE LOWER(sku)=LOWER($sku) AND deleted_at IS NULL LIMIT 1), 0)", ("$sku", extraSku));
                if (pid > 0 && !candidateProdIds.Contains(pid))
                    candidateProdIds.Add(pid);
            }

            foreach (var candPid in candidateProdIds)
            {
                using var sq = Cmd(c, tx, @"
                    SELECT s.id, s.group_id, s.name
                    FROM v7_supplier_group_prices gp
                    JOIN suppliers s ON s.group_id = gp.supplier_group_id
                    LEFT JOIN supplier_groups sg ON sg.id = s.group_id
                    WHERE gp.product_id = $p
                      AND gp.deleted_at IS NULL
                      AND s.deleted_at IS NULL
                      AND UPPER(COALESCE(sg.code,'')) <> 'HOANTRA'
                      AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%'
                      AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%'
                    ORDER BY gp.effective_from DESC, s.id ASC
                    LIMIT 1",
                    ("$p", candPid));
                using var sr = sq.ExecuteReader();
                if (sr.Read())
                {
                    resolvedSupplierId = sr.GetInt64(0);
                    resolvedSupGroupId = sr.IsDBNull(1) ? null : sr.GetInt64(1);
                    resolvedSupplierName = sr.IsDBNull(2) ? "" : sr.GetString(2);
                    break;
                }
            }
        }

        // 2. Tra cứu Giá gia hạn trả NCC (12 tháng):
        // 2a. Riêng dòng Xanh GPS (SP000001) có bậc gói đặc thù DX00019 (HTX TĐT, TTĐ = 660k) khác mức chuẩn DX00025 (440k): kiểm tra nếu nhóm KH khớp DX00019 trước
        long annualCost = 0;
        if (string.Equals(sku.Trim(), "SP000001", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var gid in chain)
            {
                var matchedSpecial = Scalar(c, tx, @"
                    SELECT COALESCE(
                        NULLIF((SELECT MAX(COALESCE(NULLIF(sgp.renewal_cost_vnd,0), sgp.unit_cost_vnd)) FROM v7_supplier_group_prices sgp WHERE sgp.product_id = p2.id AND sgp.deleted_at IS NULL), 0),
                        p2.base_cost_vnd,
                        0)
                    FROM v7_group_prices gp
                    JOIN products p2 ON p2.id = gp.product_id
                    WHERE gp.group_id = $g
                      AND LOWER(p2.sku) = 'dx00019'
                      AND p2.deleted_at IS NULL AND gp.deleted_at IS NULL
                      AND gp.effective_from <= $d AND (gp.effective_to IS NULL OR gp.effective_to >= $d)
                    ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1",
                    ("$g", gid), ("$d", day));
                if (matchedSpecial > 0)
                {
                    annualCost = matchedSpecial;
                    break;
                }
            }
        }

        // 2b. Ưu tiên đọc trực tiếp cột Giá gia hạn trả NCC (renewal_cost_vnd) trên dòng thiết bị chính tại Bảng giá Nhóm NCC
        if (annualCost <= 0)
        {
            annualCost = LookupSupplierGroupRenewalCost(c, tx, resolvedSupGroupId, productId, day);
        }

        // 2c. Nếu dòng thiết bị có các mã tương đương cùng hãng (VD: Nasa DX00002 / SP000019 / DX00026; Cam SP000012 / CAM4CH)
        if (annualCost <= 0 && siblingSkus.Length > 0)
        {
            foreach (var sibSku in siblingSkus)
            {
                var sibId = Scalar(c, tx, "SELECT COALESCE((SELECT id FROM products WHERE LOWER(sku)=LOWER($sku) AND deleted_at IS NULL LIMIT 1), 0)", ("$sku", sibSku));
                if (sibId > 0 && sibId != productId)
                {
                    annualCost = LookupSupplierGroupRenewalCost(c, tx, resolvedSupGroupId, sibId, day);
                    if (annualCost > 0) break;
                }
            }
        }

        // 2d. Tương thích ngược với các mã sản phẩm dịch vụ gia hạn cũ (DX00018..DX00025) nếu cột renewal_cost_vnd chưa nhập
        if (annualCost <= 0 && pairedSkus.Length > 0)
        {
            foreach (var gid in chain)
            {
                foreach (var pSku in pairedSkus)
                {
                    using var q = Cmd(c, tx, @"
                        SELECT COALESCE(
                            NULLIF((SELECT MAX(COALESCE(NULLIF(sgp.renewal_cost_vnd,0), sgp.unit_cost_vnd)) FROM v7_supplier_group_prices sgp WHERE sgp.product_id = p2.id AND sgp.deleted_at IS NULL), 0),
                            p2.base_cost_vnd,
                            0)
                        FROM v7_group_prices gp
                        JOIN products p2 ON p2.id = gp.product_id
                        WHERE gp.group_id = $g
                          AND LOWER(p2.sku) = LOWER($sku)
                          AND p2.deleted_at IS NULL AND gp.deleted_at IS NULL
                          AND gp.effective_from <= $d AND (gp.effective_to IS NULL OR gp.effective_to >= $d)
                        ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1",
                        ("$g", gid), ("$sku", pSku), ("$d", day));
                    var found = q.ExecuteScalar();
                    if (found is not null && Convert.ToInt64(found) > 0)
                    {
                        annualCost = Convert.ToInt64(found);
                        break;
                    }
                }
                if (annualCost > 0) break;
            }

            if (annualCost <= 0)
            {
                foreach (var pSku in pairedSkus)
                {
                    var fallback = Scalar(c, tx, @"
                        SELECT COALESCE(
                            NULLIF((SELECT MAX(COALESCE(NULLIF(sgp.renewal_cost_vnd,0), sgp.unit_cost_vnd)) FROM v7_supplier_group_prices sgp WHERE sgp.product_id = p2.id AND sgp.deleted_at IS NULL), 0),
                            p2.base_cost_vnd,
                            0)
                        FROM products p2
                        WHERE LOWER(p2.sku) = LOWER($sku) AND p2.deleted_at IS NULL
                        LIMIT 1", ("$sku", pSku));
                    if (fallback > 0)
                    {
                        annualCost = fallback;
                        break;
                    }
                }
            }
        }

        if (annualCost <= 0)
            return new RenewalSupplierCostQuote(resolvedSupplierId, resolvedSupplierName, 0, 0);

        var effMonths = ComputeEffectiveRenewalMonths(durationMonths, baseExpiry, customTargetExpiry);
        var totalCost = effMonths == 12m ? annualCost
            : effMonths == 24m ? annualCost * 2
            : effMonths == 36m ? annualCost * 3
            : RoundToThousand(annualCost * effMonths / 12m);

        return new RenewalSupplierCostQuote(resolvedSupplierId, resolvedSupplierName, annualCost, totalCost);
    }

    /// <summary>
    /// Tra cứu giá vốn dịch vụ gia hạn trả hãng theo Nhóm KH / Dòng thiết bị và thời hạn gia hạn.
    /// </summary>
    public static long ResolveRenewalCostForDuration(
        SqliteConnection c,
        SqliteTransaction? tx,
        long customerId,
        long productId,
        int durationMonths = 12,
        DateTime? baseExpiry = null,
        DateTime? customTargetExpiry = null,
        DateTime? atVn = null,
        long? stockUnitId = null,
        long? explicitSupplierId = null) =>
        ResolveRenewalSupplierAndCost(c, tx, customerId, productId, durationMonths, baseExpiry, customTargetExpiry, atVn, stockUnitId, explicitSupplierId).TotalCostVnd;

    public static long ResolveRenewalPrice(
        SqliteConnection c,
        SqliteTransaction? tx,
        long customerId,
        long productId,
        DateTime? atVn = null)
    {
        var day = (atVn ?? VnDateTimeHelper.TodayVn).ToString("yyyy-MM-dd");
        var chain = GetCustomerGroupChain(c, tx, customerId);

        string sku = "";
        long declaredRenewal = 0;
        string kind = "GOODS";
        using (var pq = Cmd(c, tx, @"
            SELECT p.sku, p.renewal_fee_vnd, COALESCE(m.product_kind, 'GOODS')
            FROM products p
            LEFT JOIN product_catalog_metadata m ON m.product_id = p.id
            WHERE p.id = $p", ("$p", productId)))
        using (var pr = pq.ExecuteReader())
        {
            if (pr.Read())
            {
                sku = pr.IsDBNull(0) ? "" : pr.GetString(0);
                declaredRenewal = pr.IsDBNull(1) ? 0 : pr.GetInt64(1);
                kind = pr.IsDBNull(2) ? "GOODS" : pr.GetString(2);
            }
        }

        var pairedSkus = GetPairedRenewalSkus(sku);

        foreach (var gid in chain)
        {
            // 1. Kiểm tra trực tiếp theo product_id của thiết bị tại bậc nhóm hiện tại
            using (var q = Cmd(c, tx, @"
                SELECT renewal_price_vnd, installed_price_vnd, standard_price_vnd
                FROM v7_group_prices
                WHERE group_id = $g
                  AND product_id = $p
                  AND deleted_at IS NULL
                  AND effective_from <= $d
                  AND (effective_to IS NULL OR effective_to >= $d)
                ORDER BY effective_from DESC, id DESC
                LIMIT 1",
                ("$g", gid), ("$p", productId), ("$d", day)))
            using (var r = q.ExecuteReader())
            {
                if (r.Read())
                {
                    var ren = r.GetInt64(0);
                    var inst = r.GetInt64(1);
                    var std = r.GetInt64(2);
                    var direct = ren > 0 ? ren : (kind == "SERVICE" ? (inst > 0 ? inst : std) : 0);
                    if (direct > 0)
                        return direct;
                }
            }

            // 2. Trong CÙNG bậc nhóm hiện tại: kiểm tra gói dịch vụ gia hạn tương ứng (VD: SP000001 <-> DX00019 / DX00025 / DX00017)
            foreach (var pSku in pairedSkus)
            {
                using var q2 = Cmd(c, tx, @"
                    SELECT gp.renewal_price_vnd, gp.installed_price_vnd, gp.standard_price_vnd
                    FROM v7_group_prices gp
                    JOIN products p2 ON p2.id = gp.product_id
                    LEFT JOIN product_catalog_metadata m2 ON m2.product_id = p2.id
                    WHERE gp.group_id = $g
                      AND LOWER(p2.sku) = LOWER($sku)
                      AND p2.deleted_at IS NULL
                      AND gp.deleted_at IS NULL
                      AND (COALESCE(m2.product_kind, 'GOODS') = 'SERVICE' OR LOWER(p2.name) LIKE 'gia hạn%')
                      AND gp.effective_from <= $d
                      AND (gp.effective_to IS NULL OR gp.effective_to >= $d)
                    ORDER BY gp.effective_from DESC, gp.id DESC
                    LIMIT 1",
                    ("$g", gid), ("$sku", pSku), ("$d", day));
                using var r2 = q2.ExecuteReader();
                if (r2.Read())
                {
                    var ren = r2.GetInt64(0);
                    var inst = r2.GetInt64(1);
                    var std = r2.GetInt64(2);
                    var pairedPrice = ren > 0 ? ren : inst > 0 ? inst : std;
                    if (pairedPrice > 0)
                        return pairedPrice;
                }
            }
        }

        // 3. Nhóm con & Nhóm cha đều không có -> trả về đúng Giá gia hạn khai báo trên Danh mục Sản phẩm
        return declaredRenewal;
    }

    public static long LookupDeclaredProductOrderPrice(SqliteConnection c, SqliteTransaction? tx, long productId, string priceMode = "INSTALLED")
    {
        var hasStdCol = false;
        using (var ti = Cmd(c, tx, "PRAGMA table_info(products)"))
        using (var tr = ti.ExecuteReader())
        {
            while (tr.Read())
            {
                if (string.Equals(tr.GetString(1), "standard_price_vnd", StringComparison.OrdinalIgnoreCase))
                {
                    hasStdCol = true;
                    break;
                }
            }
        }

        var sql = hasStdCol
            ? @"SELECT COALESCE(p.standard_price_vnd,0), COALESCE(p.install_fee_vnd,0), COALESCE(p.renewal_fee_vnd,0), COALESCE(p.base_cost_vnd,0), COALESCE(m.product_kind,'GOODS')
                FROM products p LEFT JOIN product_catalog_metadata m ON m.product_id=p.id WHERE p.id=$p"
            : @"SELECT 0, COALESCE(p.install_fee_vnd,0), COALESCE(p.renewal_fee_vnd,0), COALESCE(p.base_cost_vnd,0), COALESCE(m.product_kind,'GOODS')
                FROM products p LEFT JOIN product_catalog_metadata m ON m.product_id=p.id WHERE p.id=$p";

        using var cmd = Cmd(c, tx, sql, ("$p", productId));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return 0;

        var stdPrice = r.GetInt64(0);
        var installFee = r.GetInt64(1);
        var renewalFee = r.GetInt64(2);
        var baseCost = r.GetInt64(3);
        var kind = r.GetString(4);

        if (kind == "SERVICE")
            return stdPrice > 0 ? stdPrice : renewalFee > 0 ? renewalFee : installFee;

        if (stdPrice > 0)
            return priceMode == "STANDARD" ? stdPrice : stdPrice + installFee;

        var supCost = Scalar(c, tx, @"
            SELECT COALESCE(
                (SELECT gp.unit_cost_vnd FROM v7_supplier_group_prices gp
                 WHERE gp.product_id=$p AND gp.deleted_at IS NULL AND gp.unit_cost_vnd>0
                 ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1),
                $bc, 0)", ("$p", productId), ("$bc", baseCost));
        return priceMode == "STANDARD" ? supCost : supCost + installFee;
    }

    /// <summary>
    /// Mốc an toàn kế toán: Tuyệt đối KHÔNG tự động đẩy công nợ gia hạn NCC về kỳ Tháng 10/2026 trở về trước
    /// (để bảo toàn số chốt đầu kỳ NK-NCC00001-T10, NK-NCC00002-T10, NK-NCC00003-T10).
    /// </summary>
    public const string RenewalSupplierDebtMinDate = "2026-11-01";

    public static void EnsureRenewalSupplierSchema(SqliteConnection c, SqliteTransaction? tx = null)
    {
        static HashSet<string> TableCols(SqliteConnection conn, SqliteTransaction? tran, string table)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var cmd = Cmd(conn, tran, $"PRAGMA table_info({table})");
            using var r = cmd.ExecuteReader();
            while (r.Read()) set.Add(r.GetString(1));
            return set;
        }

        var supPriceCols = TableCols(c, tx, "v7_supplier_group_prices");
        if (supPriceCols.Count > 0 && !supPriceCols.Contains("renewal_cost_vnd"))
            Exec(c, tx, "ALTER TABLE v7_supplier_group_prices ADD COLUMN renewal_cost_vnd INTEGER NOT NULL DEFAULT 0");

        var ordCols = TableCols(c, tx, "v7_orders");
        if (ordCols.Count > 0 && !ordCols.Contains("record_supplier_debt"))
            Exec(c, tx, "ALTER TABLE v7_orders ADD COLUMN record_supplier_debt INTEGER NOT NULL DEFAULT 1");

        var lineCols = TableCols(c, tx, "v7_order_lines");
        if (lineCols.Count > 0)
        {
            if (!lineCols.Contains("supplier_id"))
                Exec(c, tx, "ALTER TABLE v7_order_lines ADD COLUMN supplier_id INTEGER REFERENCES suppliers(id)");
            if (!lineCols.Contains("is_custom_cost"))
                Exec(c, tx, "ALTER TABLE v7_order_lines ADD COLUMN is_custom_cost INTEGER NOT NULL DEFAULT 0");
        }

        var renCols = TableCols(c, tx, "renewals");
        if (renCols.Count > 0)
        {
            if (!renCols.Contains("renewal_supplier_id"))
                Exec(c, tx, "ALTER TABLE renewals ADD COLUMN renewal_supplier_id INTEGER REFERENCES suppliers(id)");
            if (!renCols.Contains("renewal_cost_vnd"))
                Exec(c, tx, "ALTER TABLE renewals ADD COLUMN renewal_cost_vnd INTEGER NOT NULL DEFAULT 0");
            if (!renCols.Contains("record_supplier_debt"))
                Exec(c, tx, "ALTER TABLE renewals ADD COLUMN record_supplier_debt INTEGER NOT NULL DEFAULT 1");
            if (!renCols.Contains("is_custom_cost"))
                Exec(c, tx, "ALTER TABLE renewals ADD COLUMN is_custom_cost INTEGER NOT NULL DEFAULT 0");
        }
    }

    /// <summary>
    /// Tạo mới / cập nhật / hủy mềm chứng từ Công nợ Phải trả Nhà cung cấp (invoice_type = 'PURCHASE', mã GNCC-...)
    /// cho một Đơn gia hạn GH7-... (gộp gọn 1 chứng từ trên mỗi NCC tham gia trong đơn).
    /// </summary>
    public static int SyncRenewalOrderSupplierInvoices(
        SqliteConnection c,
        SqliteTransaction? tx,
        long orderId,
        long? actorId = null,
        bool isMainDev = false)
    {
        if (orderId <= 0) return 0;
        EnsureRenewalSupplierSchema(c, tx);

        string ordCode = "";
        string ordKind = "";
        string ordStatus = "";
        bool ordDeleted = false;
        long headerCustId = 0;
        string rawActAt = "";
        string rawCreatedAt = "";
        bool recordSupDebt = true;

        var ordCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var ti = Cmd(c, tx, "PRAGMA table_info(v7_orders)"))
        using (var tr = ti.ExecuteReader())
        {
            while (tr.Read()) ordCols.Add(tr.GetString(1));
        }
        var hasOrdDeleted = ordCols.Contains("deleted_at");

        using (var oq = Cmd(c, tx, $@"
            SELECT code,
                   COALESCE(order_kind, 'INSTALL'),
                   COALESCE(status, ''),
                   {(hasOrdDeleted ? "CASE WHEN deleted_at IS NOT NULL THEN 1 ELSE 0 END" : "0")},
                   customer_id,
                   COALESCE(activated_at, ''),
                   COALESCE(created_at, ''),
                   COALESCE(record_supplier_debt, 1)
            FROM v7_orders
            WHERE id = $id", ("$id", orderId)))
        using (var or = oq.ExecuteReader())
        {
            if (!or.Read()) return 0;
            ordCode = or.IsDBNull(0) ? $"GH7-{orderId:000000}" : or.GetString(0);
            ordKind = or.GetString(1);
            ordStatus = or.GetString(2);
            ordDeleted = or.GetInt64(3) == 1;
            headerCustId = or.GetInt64(4);
            rawActAt = or.GetString(5);
            rawCreatedAt = or.GetString(6);
            recordSupDebt = or.GetInt64(7) == 1;
        }

        var invCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var ti = Cmd(c, tx, "PRAGMA table_info(invoices)"))
        using (var tr = ti.ExecuteReader())
        {
            while (tr.Read()) invCols.Add(tr.GetString(1));
        }
        var hasInvDeleted = invCols.Contains("deleted_at");
        var hasInvDeletedBy = invCols.Contains("deleted_by");
        var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);

        void VoidOrDeleteUnlockedPurchaseInvoice(long invId)
        {
            var isLocked = Scalar(c, tx, "SELECT COALESCE(is_locked, 0) FROM invoices WHERE id=$i", ("$i", invId)) == 1;
            if (isLocked && !isMainDev) return;
            var allocCnt = Scalar(c, tx, $"SELECT COUNT(*) FROM payment_allocations WHERE invoice_id=$i {(hasInvDeleted ? "AND deleted_at IS NULL" : "")}", ("$i", invId));
            if (allocCnt > 0) return;

            if (isMainDev)
            {
                Exec(c, tx, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", invId));
                Exec(c, tx, "DELETE FROM invoices WHERE id=$i", ("$i", invId));
            }
            else if (hasInvDeleted)
            {
                if (hasInvDeletedBy)
                {
                    Exec(c, tx, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                        ("$now", nowIso), ("$actor", actorId is > 0 ? actorId : null), ("$i", invId));
                    Exec(c, tx, "UPDATE invoices SET status='VOID', deleted_at=$now, deleted_by=$actor WHERE id=$i AND deleted_at IS NULL",
                        ("$now", nowIso), ("$actor", actorId is > 0 ? actorId : null), ("$i", invId));
                }
                else
                {
                    Exec(c, tx, "UPDATE invoice_lines SET deleted_at=$now WHERE invoice_id=$i AND deleted_at IS NULL", ("$now", nowIso), ("$i", invId));
                    Exec(c, tx, "UPDATE invoices SET status='VOID', deleted_at=$now WHERE id=$i AND deleted_at IS NULL", ("$now", nowIso), ("$i", invId));
                }
            }
            else
            {
                Exec(c, tx, "UPDATE invoices SET amount_vnd=0, status='VOID' WHERE id=$i", ("$i", invId));
            }
        }

        // Xác định ngày chứng từ gia hạn (yyyy-MM-dd)
        string renStr = "";
        string[] dateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"];
        if (!string.IsNullOrWhiteSpace(rawActAt))
        {
            var cand = rawActAt.Trim();
            if (cand.Length >= 10 && DateTime.TryParseExact(cand[..10], dateFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dtAct))
                renStr = dtAct.ToString("yyyy-MM-dd");
            else if (DateTime.TryParseExact(cand, dateFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dtAct2))
                renStr = dtAct2.ToString("yyyy-MM-dd");
        }
        if (string.IsNullOrWhiteSpace(renStr))
        {
            using var rq = Cmd(c, tx, $"SELECT COALESCE(substr(trim(renewed_at),1,10),'') FROM renewals WHERE v7_order_id=$o {(hasInvDeleted ? "AND deleted_at IS NULL" : "")} ORDER BY id ASC LIMIT 1", ("$o", orderId));
            var fromRen = rq.ExecuteScalar()?.ToString() ?? "";
            if (fromRen.Length == 10 && DateTime.TryParseExact(fromRen, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dtRen))
                renStr = dtRen.ToString("yyyy-MM-dd");
        }
        if (string.IsNullOrWhiteSpace(renStr) && rawCreatedAt.Trim().Length >= 10 &&
            DateTime.TryParseExact(rawCreatedAt.Trim()[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dtCr))
        {
            renStr = dtCr.ToString("yyyy-MM-dd");
        }
        if (string.IsNullOrWhiteSpace(renStr))
            renStr = VnDateTimeHelper.TodayVn.ToString("yyyy-MM-dd");

        var existingPurInvs = new List<(long InvId, long SupId, bool IsLocked, string IssuedAt)>();
        using (var eq = Cmd(c, tx, $@"
            SELECT id, COALESCE(supplier_id, 0), COALESCE(is_locked, 0), COALESCE(issued_at, '')
            FROM invoices
            WHERE v7_order_id = $o
              AND invoice_type = 'PURCHASE'
              {(hasInvDeleted ? "AND deleted_at IS NULL" : "")}
              AND status <> 'VOID'
            ORDER BY id ASC", ("$o", orderId)))
        using (var er = eq.ExecuteReader())
        {
            while (er.Read())
                existingPurInvs.Add((er.GetInt64(0), er.GetInt64(1), er.GetInt64(2) == 1, er.GetString(3)));
        }

        // Nếu đơn bị hủy / xóa, hoặc tắt treo công nợ NCC, hoặc ngày gia hạn thuộc kỳ chốt cũ T10 trở về trước (< 2026-11-01):
        if (!string.Equals(ordKind, "RENEWAL", StringComparison.OrdinalIgnoreCase)
            || ordStatus == "CANCELLED"
            || ordDeleted
            || !recordSupDebt
            || string.CompareOrdinal(renStr, RenewalSupplierDebtMinDate) < 0)
        {
            foreach (var oldInv in existingPurInvs)
                VoidOrDeleteUnlockedPurchaseInvoice(oldInv.InvId);
            return 0;
        }

        var renDateParsed = DateTime.ParseExact(renStr, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var todayStr = VnDateTimeHelper.TodayVn.ToString("yyyy-MM-dd");
        var defaultIssuedStr = renStr == todayStr
            ? $"{renStr} {VnDateTimeHelper.NowVn:HH:mm:ss}"
            : $"{renStr} 12:00:00";

        var lineItems = new List<(
            long LineId,
            long ProdId,
            long CostVnd,
            long SupId,
            string Imei,
            string Plate,
            string PrevExp,
            string NextExp,
            long StockUnitId,
            long ActId,
            long RenId,
            string DevLabel,
            int Months)>();

        using (var lq = Cmd(c, tx, $@"
            SELECT l.id,
                   l.product_id,
                   COALESCE(l.unit_cost_snapshot_vnd, 0),
                   COALESCE(l.supplier_id, 0),
                   COALESCE(l.imei, ''),
                   COALESCE(l.plate_no, ''),
                   COALESCE(l.prev_expiry, ''),
                   COALESCE(l.new_expiry, ''),
                   COALESCE(l.stock_unit_id, 0),
                   COALESCE(l.activation_id, 0),
                   COALESCE(l.renewal_id, 0),
                   COALESCE(NULLIF(a.device_type_label, ''), p.name, p.sku)
            FROM v7_order_lines l
            JOIN products p ON p.id = l.product_id
            LEFT JOIN activations a ON a.id = l.activation_id
            WHERE l.order_id = $o {(hasOrdDeleted ? "AND l.deleted_at IS NULL" : "")}
            ORDER BY l.id ASC", ("$o", orderId)))
        using (var lr = lq.ExecuteReader())
        {
            while (lr.Read())
            {
                var prevExp = lr.GetString(6);
                var nextExp = lr.GetString(7);
                var months = 12;
                if (DateTime.TryParseExact(prevExp, dateFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var pDt) &&
                    DateTime.TryParseExact(nextExp, dateFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var nDt) &&
                    nDt > pDt)
                {
                    months = Math.Max(1, (int)Math.Round((nDt - pDt).TotalDays / 30.4375));
                }
                lineItems.Add((
                    lr.GetInt64(0),
                    lr.GetInt64(1),
                    lr.GetInt64(2),
                    lr.GetInt64(3),
                    lr.GetString(4),
                    lr.GetString(5),
                    prevExp,
                    nextExp,
                    lr.GetInt64(8),
                    lr.GetInt64(9),
                    lr.GetInt64(10),
                    lr.GetString(11),
                    months));
            }
        }

        // Tự động điền supplier_id cho các dòng có giá vốn > 0 nhưng chưa gắn supplier_id
        for (int i = 0; i < lineItems.Count; i++)
        {
            var item = lineItems[i];
            if (item.SupId <= 0 && item.CostVnd > 0)
            {
                var quote = ResolveRenewalSupplierAndCost(
                    c, tx, headerCustId, item.ProdId, item.Months, null, null, renDateParsed,
                    item.StockUnitId > 0 ? item.StockUnitId : null, null);
                if (quote.SupplierId is > 0)
                {
                    var resolvedSup = quote.SupplierId.Value;
                    Exec(c, tx, "UPDATE v7_order_lines SET supplier_id=$s WHERE id=$lid", ("$s", resolvedSup), ("$lid", item.LineId));
                    if (item.RenId > 0)
                        Exec(c, tx, "UPDATE renewals SET renewal_supplier_id=$s, renewal_cost_vnd=$c WHERE id=$rid", ("$s", resolvedSup), ("$c", item.CostVnd), ("$rid", item.RenId));
                    lineItems[i] = item with { SupId = resolvedSup };
                }
            }
        }

        var validGroups = lineItems
            .Where(x => x.SupId > 0 && x.CostVnd > 0 && !IsInternalReturnSupplier(c, tx, x.SupId))
            .GroupBy(x => x.SupId)
            .ToDictionary(g => g.Key, g => g.ToList());

        int createdCount = 0;

        foreach (var (supId, grp) in validGroups)
        {
            var totalSupCost = grp.Sum(x => x.CostVnd);
            string supName = "";
            using (var sq = Cmd(c, tx, "SELECT COALESCE(name, code, '') FROM suppliers WHERE id=$s", ("$s", supId)))
            {
                supName = sq.ExecuteScalar()?.ToString() ?? $"NCC#{supId}";
            }

            var summaryNote = grp.Count == 1
                ? $"Phí gia hạn trả NCC ({supName}) — Đơn {ordCode} ({grp[0].Months} tháng) · Thiết bị: {grp[0].DevLabel} (IMEI: {grp[0].Imei}{(string.IsNullOrWhiteSpace(grp[0].Plate) ? "" : $" · Biển số: {grp[0].Plate}")} · Hạn: {grp[0].PrevExp} → {grp[0].NextExp})"
                : $"Phí gia hạn trả NCC ({supName}) — Đơn {ordCode} ({grp.Count} thiết bị)";
            long? singleRenId = grp.Count == 1 && grp[0].RenId > 0 ? grp[0].RenId : null;

            var matchedExisting = existingPurInvs.Where(x => x.SupId == supId).ToList();
            if (matchedExisting.Count > 0)
            {
                var primary = matchedExisting[0];
                // Nếu trước đó có nhiều hơn 1 chứng từ trùng NCC cho cùng 1 đơn, dọn chứng từ thừa chưa thanh toán
                foreach (var dup in matchedExisting.Skip(1))
                    VoidOrDeleteUnlockedPurchaseInvoice(dup.InvId);

                if (primary.IsLocked && !isMainDev)
                    continue;

                if (isMainDev)
                    Exec(c, tx, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", primary.InvId));
                else if (hasInvDeleted)
                    Exec(c, tx, "UPDATE invoice_lines SET deleted_at=$now WHERE invoice_id=$i AND deleted_at IS NULL", ("$now", nowIso), ("$i", primary.InvId));
                else
                    Exec(c, tx, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", primary.InvId));

                foreach (var rRow in grp)
                {
                    var lineDesc = $"Phí gia hạn NCC ({rRow.Months}T: {rRow.PrevExp} → {rRow.NextExp}) · {rRow.DevLabel} · IMEI: {rRow.Imei}{(string.IsNullOrWhiteSpace(rRow.Plate) ? "" : $" · BS: {rRow.Plate}")}";
                    Exec(c, tx, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,1,$u)",
                        ("$i", primary.InvId), ("$d", lineDesc), ("$p", rRow.ProdId), ("$u", rRow.CostVnd));
                }

                var paid = Scalar(c, tx, $"SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i {(hasInvDeleted ? "AND deleted_at IS NULL" : "")}", ("$i", primary.InvId));
                var offset = Scalar(c, tx, "SELECT COALESCE(offset_vnd,0) FROM invoices WHERE id=$i", ("$i", primary.InvId));
                var settled = paid + offset;
                if (!isMainDev && settled > 0 && totalSupCost < settled)
                {
                    throw new InvalidOperationException($"Chứng từ công nợ NCC ({supName}) của đơn {ordCode} đã thanh toán / cấn trừ {settled:N0} ₫, không thể điều chỉnh giảm tổng giá trả NCC xuống {totalSupCost:N0} ₫ thấp hơn số tiền đã chi.");
                }
                var nextSt = totalSupCost <= 0 ? "PAID" : (settled <= 0 ? "OPEN" : (settled >= totalSupCost ? "PAID" : "PARTIAL"));
                var keepIssued = !string.IsNullOrWhiteSpace(primary.IssuedAt) && primary.IssuedAt.StartsWith(renStr, StringComparison.Ordinal)
                    ? primary.IssuedAt
                    : defaultIssuedStr;

                Exec(c, tx, @"
                    UPDATE invoices
                    SET supplier_id = $sup,
                        renewal_id = $ren,
                        issued_at = $issued,
                        due_at = date($renAt, '+30 days'),
                        amount_vnd = $amt,
                        status = $st,
                        notes = $notes
                    WHERE id = $i",
                    ("$sup", supId), ("$ren", singleRenId), ("$issued", keepIssued),
                    ("$renAt", renStr), ("$amt", totalSupCost), ("$st", nextSt), ("$notes", summaryNote), ("$i", primary.InvId));
            }
            else
            {
                var invNo = "GNCC-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
                Exec(c, tx, @"
                    INSERT INTO invoices(invoice_no,invoice_type,supplier_id,v7_order_id,renewal_id,issued_at,due_at,amount_vnd,status,notes)
                    VALUES($no,'PURCHASE',$sup,$ord,$ren,$issued,date($renAt,'+30 days'),$amt,'OPEN',$notes)",
                    ("$no", invNo), ("$sup", supId), ("$ord", orderId), ("$ren", singleRenId),
                    ("$issued", defaultIssuedStr), ("$renAt", renStr), ("$amt", totalSupCost), ("$notes", summaryNote));
                var newInvId = Scalar(c, tx, "SELECT last_insert_rowid()");

                foreach (var rRow in grp)
                {
                    var lineDesc = $"Phí gia hạn NCC ({rRow.Months}T: {rRow.PrevExp} → {rRow.NextExp}) · {rRow.DevLabel} · IMEI: {rRow.Imei}{(string.IsNullOrWhiteSpace(rRow.Plate) ? "" : $" · BS: {rRow.Plate}")}";
                    Exec(c, tx, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,1,$u)",
                        ("$i", newInvId), ("$d", lineDesc), ("$p", rRow.ProdId), ("$u", rRow.CostVnd));
                }
                createdCount++;
            }
        }

        // Hủy mềm các chứng từ PURCHASE trên đơn này thuộc về NCC không còn dòng chi phí hợp lệ
        foreach (var oldInv in existingPurInvs.Where(x => !validGroups.ContainsKey(x.SupId)))
        {
            VoidOrDeleteUnlockedPurchaseInvoice(oldInv.InvId);
        }

        return createdCount;
    }

    /// <summary>
    /// Đồng bộ an toàn công nợ gia hạn trả NCC cho toàn bộ các Đơn gia hạn GH7-... từ kỳ 01/11/2026 trở đi (>= 2026-11-01).
    /// - Tuyệt đối bỏ qua <= 2026-10-31 để không trùng số chốt công nợ T10 (NK-NCC00001-T10..NK-NCC00003-T10).
    /// - Khi nhân sự mới nhập bổ sung hoặc sửa Giá gia hạn trả NCC ở Danh mục (recalculateSupplierGroupId > 0),
    ///   các đơn chưa khóa sổ thuộc nhóm NCC đó (bao gồm 15 xe Nasa T11 & T12 đang có giá vốn 0 ₫) sẽ tự động cập nhật giá vốn & sinh công nợ GNCC ngay.
    /// </summary>
    public static (int OrdersSynced, int InvoicesCreated) SyncHistoricalRenewalSupplierDebt(
        SqliteConnection c,
        SqliteTransaction? tx,
        long? recalculateSupplierGroupId = null,
        long? actorId = null,
        bool isMainDev = false)
    {
        EnsureRenewalSupplierSchema(c, tx);
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();

        var ordCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var ti = Cmd(c, tx, "PRAGMA table_info(v7_orders)"))
        using (var tr = ti.ExecuteReader())
        {
            while (tr.Read()) ordCols.Add(tr.GetString(1));
        }
        var hasDeleted = ordCols.Contains("deleted_at");

        var candidateOrders = new List<(long OrdId, long CustId, string ActAt, string CreatedAt, bool RecordDebt)>();
        using (var q = Cmd(c, tx, $@"
            SELECT o.id,
                   o.customer_id,
                   COALESCE(o.activated_at, ''),
                   COALESCE(o.created_at, ''),
                   COALESCE(o.record_supplier_debt, 1)
            FROM v7_orders o
            WHERE COALESCE(o.order_kind, '') = 'RENEWAL'
              AND o.status = 'COMPLETED'
              {(hasDeleted ? "AND o.deleted_at IS NULL" : "")}
            ORDER BY o.id ASC"))
        using (var r = q.ExecuteReader())
        {
            while (r.Read())
                candidateOrders.Add((r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetInt64(4) == 1));
        }

        string[] dateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"];
        int ordersSynced = 0;
        int invoicesCreated = 0;

        foreach (var ord in candidateOrders)
        {
            string renStr = "";
            if (!string.IsNullOrWhiteSpace(ord.ActAt))
            {
                var cand = ord.ActAt.Trim();
                if (cand.Length >= 10 && DateTime.TryParseExact(cand[..10], dateFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d1))
                    renStr = d1.ToString("yyyy-MM-dd");
            }
            if (string.IsNullOrWhiteSpace(renStr))
            {
                using var rq = Cmd(c, tx, $"SELECT COALESCE(substr(trim(renewed_at),1,10),'') FROM renewals WHERE v7_order_id=$o {(hasDeleted ? "AND deleted_at IS NULL" : "")} ORDER BY id ASC LIMIT 1", ("$o", ord.OrdId));
                var sRen = rq.ExecuteScalar()?.ToString() ?? "";
                if (sRen.Length == 10 && DateTime.TryParseExact(sRen, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d2))
                    renStr = d2.ToString("yyyy-MM-dd");
            }
            if (string.IsNullOrWhiteSpace(renStr) && ord.CreatedAt.Trim().Length >= 10 &&
                DateTime.TryParseExact(ord.CreatedAt.Trim()[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d3))
            {
                renStr = d3.ToString("yyyy-MM-dd");
            }

            // Chặn cứng <= 2026-10-31
            if (string.IsNullOrWhiteSpace(renStr) || string.CompareOrdinal(renStr, RenewalSupplierDebtMinDate) < 0)
                continue;

            var hasLockedInv = Scalar(c, tx, $"SELECT COUNT(*) FROM invoices WHERE v7_order_id=$o {(hasDeleted ? "AND deleted_at IS NULL" : "")} AND COALESCE(is_locked,0)=1", ("$o", ord.OrdId)) > 0;
            if (hasLockedInv && !isMainDev)
                continue;

            if (!ord.RecordDebt)
            {
                SyncRenewalOrderSupplierInvoices(c, tx, ord.OrdId, actorId, isMainDev);
                continue;
            }

            var renDateParsed = DateTime.ParseExact(renStr, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

            var hasAllocatedPurPayment = Scalar(c, tx, $@"
                SELECT COUNT(*)
                FROM payment_allocations pa
                JOIN invoices inv ON inv.id = pa.invoice_id
                WHERE inv.v7_order_id = $o
                  AND inv.invoice_type = 'PURCHASE'
                  {(hasDeleted ? "AND inv.deleted_at IS NULL AND pa.deleted_at IS NULL" : "")}", ("$o", ord.OrdId)) > 0;

            var lines = new List<(long LineId, long ProdId, long CurCost, long CurSupId, string PrevExp, string NextExp, long StockUnitId, long RenId, bool IsCustomCost)>();
            using (var lq = Cmd(c, tx, $@"
                SELECT id, product_id, COALESCE(unit_cost_snapshot_vnd, 0), COALESCE(supplier_id, 0),
                       COALESCE(prev_expiry, ''), COALESCE(new_expiry, ''), COALESCE(stock_unit_id, 0), COALESCE(renewal_id, 0),
                       COALESCE(is_custom_cost, 0)
                FROM v7_order_lines
                WHERE order_id = $o {(hasDeleted ? "AND deleted_at IS NULL" : "")}
                ORDER BY id ASC", ("$o", ord.OrdId)))
            using (var lr = lq.ExecuteReader())
            {
                while (lr.Read())
                {
                    lines.Add((lr.GetInt64(0), lr.GetInt64(1), lr.GetInt64(2), lr.GetInt64(3),
                               lr.GetString(4), lr.GetString(5), lr.GetInt64(6), lr.GetInt64(7), lr.GetInt64(8) == 1));
                }
            }

            bool orderCostModified = false;
            foreach (var ln in lines)
            {
                DateTime? pDt = DateTime.TryParseExact(ln.PrevExp, dateFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var pTmp) ? pTmp.Date : null;
                DateTime? nDt = DateTime.TryParseExact(ln.NextExp, dateFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var nTmp) ? nTmp.Date : null;
                var baseExp = pDt.HasValue && pDt.Value > renDateParsed ? pDt.Value : renDateParsed;
                var durMonths = pDt.HasValue && nDt.HasValue && nDt.Value > pDt.Value
                    ? Math.Max(1, (int)Math.Round((nDt.Value - pDt.Value).TotalDays / 30.4375))
                    : 12;

                var quote = ResolveRenewalSupplierAndCost(
                    c, tx, ord.CustId, ln.ProdId, durMonths, baseExp, nDt, renDateParsed,
                    ln.StockUnitId > 0 ? ln.StockUnitId : null,
                    ln.CurSupId > 0 ? ln.CurSupId : null);

                long nextSupId = ln.CurSupId > 0 ? ln.CurSupId : (quote.SupplierId ?? 0);
                long nextCost = ln.CurCost;

                bool belongsToRecalcGroup = false;
                if (recalculateSupplierGroupId is > 0 && nextSupId > 0)
                {
                    belongsToRecalcGroup = Scalar(c, tx, "SELECT COUNT(*) FROM suppliers WHERE id=$s AND group_id=$g",
                        ("$s", nextSupId), ("$g", recalculateSupplierGroupId.Value)) > 0;
                }

                // Bảo vệ tuyệt đối các dòng người dùng đã chủ động chỉnh giá NCC trên đơn (IsCustomCost == true)
                // hoặc các đơn đã phát sinh phiếu chi phân bổ thanh toán (hasAllocatedPurPayment == true)
                if (!ln.IsCustomCost && !hasAllocatedPurPayment)
                {
                    if ((ln.CurCost <= 0 && quote.TotalCostVnd > 0) || (belongsToRecalcGroup && quote.TotalCostVnd != ln.CurCost))
                    {
                        nextCost = quote.TotalCostVnd;
                    }
                }

                if (nextSupId != ln.CurSupId || nextCost != ln.CurCost)
                {
                    Exec(c, tx, "UPDATE v7_order_lines SET supplier_id=$sup, unit_cost_snapshot_vnd=$cost WHERE id=$lid",
                        ("$sup", nextSupId > 0 ? nextSupId : null), ("$cost", nextCost), ("$lid", ln.LineId));
                    if (ln.RenId > 0)
                    {
                        Exec(c, tx, "UPDATE renewals SET renewal_supplier_id=$sup, renewal_cost_vnd=$cost WHERE id=$rid",
                            ("$sup", nextSupId > 0 ? nextSupId : null), ("$cost", nextCost), ("$rid", ln.RenId));
                    }
                    if (nextCost != ln.CurCost)
                        orderCostModified = true;
                }
            }

            if (orderCostModified)
            {
                var newHeaderCost = Scalar(c, tx, $"SELECT COALESCE(SUM(unit_cost_snapshot_vnd * quantity), 0) FROM v7_order_lines WHERE order_id=$o {(hasDeleted ? "AND deleted_at IS NULL" : "")}", ("$o", ord.OrdId));
                Exec(c, tx, "UPDATE v7_orders SET unit_cost_snapshot_vnd=$cost WHERE id=$o", ("$cost", newHeaderCost), ("$o", ord.OrdId));
            }

            var created = SyncRenewalOrderSupplierInvoices(c, tx, ord.OrdId, actorId, isMainDev);
            invoicesCreated += created;
            ordersSynced++;
        }

        return (ordersSynced, invoicesCreated);
    }

    public sealed record PartnerOrderSupplierCostQuote(
        long? SupplierId,
        string SupplierName,
        long UnitCostVnd);

    private static long LookupSupplierGroupBuyCost(
        SqliteConnection c,
        SqliteTransaction? tx,
        long? supplierGroupId,
        long targetProductId,
        string day)
    {
        if (supplierGroupId is > 0)
        {
            var exact = Scalar(c, tx, @"
                SELECT COALESCE((
                    SELECT gp.unit_cost_vnd
                    FROM v7_supplier_group_prices gp
                    WHERE gp.supplier_group_id = $sg
                      AND gp.product_id = $p
                      AND gp.deleted_at IS NULL
                      AND gp.unit_cost_vnd > 0
                      AND gp.effective_from <= $d
                      AND (gp.effective_to IS NULL OR gp.effective_to >= $d)
                    ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1
                ), (
                    SELECT gp2.unit_cost_vnd
                    FROM v7_supplier_group_prices gp2
                    WHERE gp2.supplier_group_id = $sg
                      AND gp2.product_id = $p
                      AND gp2.deleted_at IS NULL
                      AND gp2.unit_cost_vnd > 0
                      AND (gp2.effective_to IS NULL OR gp2.effective_to >= $d)
                    ORDER BY gp2.effective_from ASC, gp2.id DESC LIMIT 1
                ), 0)",
                ("$sg", supplierGroupId.Value), ("$p", targetProductId), ("$d", day));
            if (exact > 0) return exact;
        }

        return Scalar(c, tx, @"
            SELECT COALESCE((
                SELECT gp.unit_cost_vnd
                FROM v7_supplier_group_prices gp
                LEFT JOIN supplier_groups sg ON sg.id = gp.supplier_group_id
                WHERE gp.product_id = $p
                  AND gp.deleted_at IS NULL
                  AND gp.unit_cost_vnd > 0
                  AND UPPER(COALESCE(sg.code,'')) <> 'HOANTRA'
                  AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%'
                  AND gp.effective_from <= $d
                  AND (gp.effective_to IS NULL OR gp.effective_to >= $d)
                ORDER BY gp.effective_from DESC, gp.id DESC LIMIT 1
            ), (
                SELECT gp2.unit_cost_vnd
                FROM v7_supplier_group_prices gp2
                LEFT JOIN supplier_groups sg2 ON sg2.id = gp2.supplier_group_id
                WHERE gp2.product_id = $p
                  AND gp2.deleted_at IS NULL
                  AND gp2.unit_cost_vnd > 0
                  AND UPPER(COALESCE(sg2.code,'')) <> 'HOANTRA'
                  AND LOWER(COALESCE(sg2.name,'')) NOT LIKE '%hoàn trả%'
                  AND (gp2.effective_to IS NULL OR gp2.effective_to >= $d)
                ORDER BY gp2.effective_from ASC, gp2.id DESC LIMIT 1
            ), 0)",
            ("$p", targetProductId), ("$d", day));
    }

    /// <summary>
    /// Xác định Nhà cung cấp cấp thiết bị &amp; Đơn giá vốn trả NCC cho đơn SO7 / TM7 chọn chế độ
    /// Hãng / NCC đi lắp (Không trừ tồn kho nội bộ: source = 'PARTNER' &amp; deduct_stock = 0).
    /// Tuyệt đối loại trừ nguồn nội bộ Thiết bị hoàn trả (HOANTRA).
    /// </summary>
    public static PartnerOrderSupplierCostQuote ResolvePartnerOrderSupplierAndCost(
        SqliteConnection c,
        SqliteTransaction? tx,
        long productId,
        DateTime? atVn = null,
        long? explicitSupplierId = null,
        string? installerHint = null)
    {
        if (productId <= 0)
            return new PartnerOrderSupplierCostQuote(null, "", 0);

        var day = (atVn ?? VnDateTimeHelper.TodayVn).ToString("yyyy-MM-dd");
        string sku = "";
        long declaredBaseCost = 0;
        using (var pq = Cmd(c, tx, "SELECT COALESCE(sku,''), COALESCE(base_cost_vnd,0) FROM products WHERE id=$p", ("$p", productId)))
        using (var pr = pq.ExecuteReader())
        {
            if (pr.Read())
            {
                sku = pr.GetString(0);
                declaredBaseCost = pr.GetInt64(1);
            }
        }
        var siblingSkus = GetSiblingDeviceSkus(sku);

        long? resolvedSupplierId = null;
        long? resolvedSupGroupId = null;
        string resolvedSupplierName = "";

        void TryLoadSupplier(long candidateSupId)
        {
            if (candidateSupId <= 0 || IsInternalReturnSupplier(c, tx, candidateSupId)) return;
            using var sq = Cmd(c, tx, "SELECT id, group_id, name FROM suppliers WHERE id=$s AND deleted_at IS NULL", ("$s", candidateSupId));
            using var sr = sq.ExecuteReader();
            if (sr.Read())
            {
                resolvedSupplierId = sr.GetInt64(0);
                resolvedSupGroupId = sr.IsDBNull(1) ? null : sr.GetInt64(1);
                resolvedSupplierName = sr.IsDBNull(2) ? "" : sr.GetString(2);
            }
        }

        if (explicitSupplierId is > 0)
        {
            if (IsInternalReturnSupplier(c, tx, explicitSupplierId.Value))
                return new PartnerOrderSupplierCostQuote(null, "", 0);
            TryLoadSupplier(explicitSupplierId.Value);
        }

        var hint = (installerHint ?? "").Trim();
        if (resolvedSupplierId is null && !string.IsNullOrWhiteSpace(hint))
        {
            var supList = new List<(long Id, long? GroupId, string Code, string Name, string GroupName)>();
            using (var sq = Cmd(c, tx, @"
                SELECT s.id, s.group_id, COALESCE(s.code,''), COALESCE(s.name,''), COALESCE(sg.name,'')
                FROM suppliers s
                LEFT JOIN supplier_groups sg ON sg.id = s.group_id
                WHERE s.deleted_at IS NULL
                  AND UPPER(COALESCE(sg.code,'')) <> 'HOANTRA'
                  AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%'
                  AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%'
                ORDER BY s.id ASC"))
            using (var sr = sq.ExecuteReader())
            {
                while (sr.Read())
                {
                    supList.Add((
                        sr.GetInt64(0),
                        sr.IsDBNull(1) ? null : sr.GetInt64(1),
                        sr.GetString(2),
                        sr.GetString(3),
                        sr.GetString(4)));
                }
            }

            var exactSup = supList.FirstOrDefault(s =>
                string.Equals(s.Name, hint, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s.Code, hint, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(s.GroupName) && string.Equals(s.GroupName, hint, StringComparison.OrdinalIgnoreCase)));

            if (exactSup.Id <= 0)
            {
                exactSup = supList.FirstOrDefault(s =>
                    (!string.IsNullOrWhiteSpace(s.Name) && (hint.Contains(s.Name, StringComparison.OrdinalIgnoreCase) || s.Name.Contains(hint, StringComparison.OrdinalIgnoreCase))) ||
                    (hint.Contains("nasa", StringComparison.OrdinalIgnoreCase) && s.Name.Contains("nasa", StringComparison.OrdinalIgnoreCase)) ||
                    (hint.Contains("xanh", StringComparison.OrdinalIgnoreCase) && s.Name.Contains("xanh", StringComparison.OrdinalIgnoreCase)) ||
                    (hint.Contains("tdc", StringComparison.OrdinalIgnoreCase) && s.Name.Contains("tdc", StringComparison.OrdinalIgnoreCase)) ||
                    (hint.Contains("chemtec", StringComparison.OrdinalIgnoreCase) && s.Name.Contains("chemtec", StringComparison.OrdinalIgnoreCase)) ||
                    (hint.Contains("bảo hiểm", StringComparison.OrdinalIgnoreCase) && s.Name.Contains("bảo hiểm", StringComparison.OrdinalIgnoreCase)) ||
                    (hint.Contains("pmp", StringComparison.OrdinalIgnoreCase) && s.Name.Contains("pmp", StringComparison.OrdinalIgnoreCase)));
            }

            if (exactSup.Id > 0)
            {
                resolvedSupplierId = exactSup.Id;
                resolvedSupGroupId = exactSup.GroupId;
                resolvedSupplierName = exactSup.Name;
            }
        }

        if (resolvedSupplierId is null)
        {
            var candidateProdIds = new List<long> { productId };
            foreach (var sibSku in siblingSkus)
            {
                var pid = Scalar(c, tx, "SELECT COALESCE((SELECT id FROM products WHERE LOWER(sku)=LOWER($sku) AND deleted_at IS NULL LIMIT 1), 0)", ("$sku", sibSku));
                if (pid > 0 && !candidateProdIds.Contains(pid))
                    candidateProdIds.Add(pid);
            }

            foreach (var candPid in candidateProdIds)
            {
                using var sq = Cmd(c, tx, @"
                    SELECT s.id, s.group_id, s.name
                    FROM v7_supplier_group_prices gp
                    JOIN suppliers s ON s.group_id = gp.supplier_group_id
                    LEFT JOIN supplier_groups sg ON sg.id = s.group_id
                    WHERE gp.product_id = $p
                      AND gp.deleted_at IS NULL
                      AND s.deleted_at IS NULL
                      AND gp.unit_cost_vnd > 0
                      AND UPPER(COALESCE(sg.code,'')) <> 'HOANTRA'
                      AND LOWER(COALESCE(s.name,'')) NOT LIKE '%hoàn trả%'
                      AND LOWER(COALESCE(sg.name,'')) NOT LIKE '%hoàn trả%'
                    ORDER BY gp.effective_from DESC, s.id ASC
                    LIMIT 1", ("$p", candPid));
                using var sr = sq.ExecuteReader();
                if (sr.Read())
                {
                    resolvedSupplierId = sr.GetInt64(0);
                    resolvedSupGroupId = sr.IsDBNull(1) ? null : sr.GetInt64(1);
                    resolvedSupplierName = sr.IsDBNull(2) ? "" : sr.GetString(2);
                    break;
                }
            }
        }

        long unitCost = LookupSupplierGroupBuyCost(c, tx, resolvedSupGroupId, productId, day);
        if (unitCost <= 0 && siblingSkus.Length > 0)
        {
            foreach (var sibSku in siblingSkus)
            {
                var sibId = Scalar(c, tx, "SELECT COALESCE((SELECT id FROM products WHERE LOWER(sku)=LOWER($sku) AND deleted_at IS NULL LIMIT 1), 0)", ("$sku", sibSku));
                if (sibId > 0 && sibId != productId)
                {
                    unitCost = LookupSupplierGroupBuyCost(c, tx, resolvedSupGroupId, sibId, day);
                    if (unitCost > 0) break;
                }
            }
        }
        if (unitCost <= 0 && declaredBaseCost > 0)
        {
            unitCost = declaredBaseCost;
        }

        return new PartnerOrderSupplierCostQuote(resolvedSupplierId, resolvedSupplierName, Math.Max(0, unitCost));
    }

    /// <summary>
    /// Tạo mới / cập nhật / hủy mềm chứng từ Công nợ Phải trả Nhà cung cấp (invoice_type = 'PURCHASE', mã LNCC-...)
    /// cho Đơn lắp đặt / Thương mại (SO7-... / TM7-...) chọn chế độ Hãng / NCC đi lắp &amp; Không trừ tồn kho nội bộ.
    /// Chốt bảo vệ chống trùng công nợ 3 lớp:
    ///   1. Chỉ kích hoạt khi order_kind NOT IN ('RENEWAL','CONSIGNMENT'), status = 'COMPLETED', source = 'PARTNER', deduct_stock = 0, parent_consignment_order_id = 0, record_supplier_debt = 1, ngày chứng từ >= 2026-11-01.
    ///   2. Bỏ qua mọi thiết bị đã có phiếu nhập kho RECEIVE hoặc có supplier_id gắn trên stock_units (thuộc tồn kho nội bộ TNM), hoặc đã xuất hiện trên chứng từ PURCHASE ngoài đơn khác.
    ///   3. Nếu đơn chuyển sang Trừ tồn kho, đổi sang INTERNAL, tắt treo công nợ NCC, hoặc hủy/xóa mềm đơn: tự động hủy chứng từ LNCC-... chưa khóa sổ / chưa phân bổ chi tiền.
    /// </summary>
    public static int SyncPartnerOrderSupplierInvoices(
        SqliteConnection c,
        SqliteTransaction? tx,
        long orderId,
        long? actorId = null,
        bool isMainDev = false)
    {
        if (orderId <= 0) return 0;
        EnsureRenewalSupplierSchema(c, tx);

        var ordCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var ti = Cmd(c, tx, "PRAGMA table_info(v7_orders)"))
        using (var tr = ti.ExecuteReader())
        {
            while (tr.Read()) ordCols.Add(tr.GetString(1));
        }
        var hasOrdDeleted = ordCols.Contains("deleted_at");
        var hasParentKg = ordCols.Contains("parent_consignment_order_id");

        string ordCode = "";
        string ordKind = "";
        string ordStatus = "";
        bool ordDeleted = false;
        long custId = 0;
        string ordSource = "";
        string ordInstaller = "";
        bool deductStock = true;
        long parentKgId = 0;
        string rawActAt = "";
        string rawCompletedAt = "";
        string rawCreatedAt = "";
        bool recordSupDebt = true;

        using (var oq = Cmd(c, tx, $@"
            SELECT code,
                   COALESCE(order_kind, 'INSTALL'),
                   COALESCE(status, ''),
                   {(hasOrdDeleted ? "CASE WHEN deleted_at IS NOT NULL THEN 1 ELSE 0 END" : "0")},
                   customer_id,
                   COALESCE(source, 'INTERNAL'),
                   COALESCE(installer, ''),
                   COALESCE(deduct_stock, 1),
                   {(hasParentKg ? "COALESCE(parent_consignment_order_id, 0)" : "0")},
                   COALESCE(activated_at, ''),
                   COALESCE(completed_at, ''),
                   COALESCE(created_at, ''),
                   COALESCE(record_supplier_debt, 1)
            FROM v7_orders
            WHERE id = $id", ("$id", orderId)))
        using (var or = oq.ExecuteReader())
        {
            if (!or.Read()) return 0;
            ordCode = or.IsDBNull(0) ? $"SO7-{orderId:000000}" : or.GetString(0);
            ordKind = or.GetString(1);
            ordStatus = or.GetString(2);
            ordDeleted = or.GetInt64(3) == 1;
            custId = or.GetInt64(4);
            ordSource = or.GetString(5);
            ordInstaller = or.GetString(6);
            deductStock = or.GetInt64(7) == 1;
            parentKgId = or.GetInt64(8);
            rawActAt = or.GetString(9);
            rawCompletedAt = or.GetString(10);
            rawCreatedAt = or.GetString(11);
            recordSupDebt = or.GetInt64(12) == 1;
        }

        // Tuyệt đối không can thiệp vào Đơn gia hạn (GH7 xử lý riêng bằng GNCC-) và Đơn ký gửi (KG7)
        if (string.Equals(ordKind, "RENEWAL", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ordKind, "CONSIGNMENT", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var invCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var ti = Cmd(c, tx, "PRAGMA table_info(invoices)"))
        using (var tr = ti.ExecuteReader())
        {
            while (tr.Read()) invCols.Add(tr.GetString(1));
        }
        var hasInvDeleted = invCols.Contains("deleted_at");
        var hasInvDeletedBy = invCols.Contains("deleted_by");
        var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);

        void VoidOrDeleteUnlockedPurchaseInvoice(long invId)
        {
            var isLocked = Scalar(c, tx, "SELECT COALESCE(is_locked, 0) FROM invoices WHERE id=$i", ("$i", invId)) == 1;
            if (isLocked && !isMainDev) return;
            var allocCnt = Scalar(c, tx, $"SELECT COUNT(*) FROM payment_allocations WHERE invoice_id=$i {(hasInvDeleted ? "AND deleted_at IS NULL" : "")}", ("$i", invId));
            if (allocCnt > 0) return;

            if (isMainDev)
            {
                Exec(c, tx, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", invId));
                Exec(c, tx, "DELETE FROM invoices WHERE id=$i", ("$i", invId));
            }
            else if (hasInvDeleted)
            {
                if (hasInvDeletedBy)
                {
                    Exec(c, tx, "UPDATE invoice_lines SET deleted_at=$now, deleted_by=$actor WHERE invoice_id=$i AND deleted_at IS NULL",
                        ("$now", nowIso), ("$actor", actorId is > 0 ? actorId : null), ("$i", invId));
                    Exec(c, tx, "UPDATE invoices SET status='VOID', deleted_at=$now, deleted_by=$actor WHERE id=$i AND deleted_at IS NULL",
                        ("$now", nowIso), ("$actor", actorId is > 0 ? actorId : null), ("$i", invId));
                }
                else
                {
                    Exec(c, tx, "UPDATE invoice_lines SET deleted_at=$now WHERE invoice_id=$i AND deleted_at IS NULL", ("$now", nowIso), ("$i", invId));
                    Exec(c, tx, "UPDATE invoices SET status='VOID', deleted_at=$now WHERE id=$i AND deleted_at IS NULL", ("$now", nowIso), ("$i", invId));
                }
            }
            else
            {
                Exec(c, tx, "UPDATE invoices SET amount_vnd=0, status='VOID' WHERE id=$i", ("$i", invId));
            }
        }

        string ordDateStr = "";
        string[] dateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"];
        foreach (var rawCand in new[] { rawActAt, rawCompletedAt, rawCreatedAt })
        {
            if (string.IsNullOrWhiteSpace(rawCand)) continue;
            var cand = rawCand.Trim();
            if (cand.Length >= 10 && DateTime.TryParseExact(cand[..10], dateFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt1))
            {
                ordDateStr = dt1.ToString("yyyy-MM-dd");
                break;
            }
            if (DateTime.TryParseExact(cand, dateFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt2))
            {
                ordDateStr = dt2.ToString("yyyy-MM-dd");
                break;
            }
        }
        if (string.IsNullOrWhiteSpace(ordDateStr))
            ordDateStr = VnDateTimeHelper.TodayVn.ToString("yyyy-MM-dd");

        var existingPurInvs = new List<(long InvId, long SupId, bool IsLocked, string IssuedAt)>();
        using (var eq = Cmd(c, tx, $@"
            SELECT id, COALESCE(supplier_id, 0), COALESCE(is_locked, 0), COALESCE(issued_at, '')
            FROM invoices
            WHERE v7_order_id = $o
              AND invoice_type = 'PURCHASE'
              {(hasInvDeleted ? "AND deleted_at IS NULL" : "")}
              AND status <> 'VOID'
            ORDER BY id ASC", ("$o", orderId)))
        using (var er = eq.ExecuteReader())
        {
            while (er.Read())
                existingPurInvs.Add((er.GetInt64(0), er.GetInt64(1), er.GetInt64(2) == 1, er.GetString(3)));
        }

        // Chốt bảo vệ #1: Nếu đơn chưa hoàn thành, bị hủy/xóa, không phải Hãng đi lắp, có trừ kho nội bộ, từ đơn ký gửi KG7, tắt treo công nợ NCC, hoặc thuộc kỳ chốt <= 31/10/2026:
        if (ordStatus != "COMPLETED"
            || ordDeleted
            || !string.Equals(ordSource, "PARTNER", StringComparison.OrdinalIgnoreCase)
            || deductStock
            || parentKgId > 0
            || !recordSupDebt
            || string.CompareOrdinal(ordDateStr, RenewalSupplierDebtMinDate) < 0)
        {
            foreach (var oldInv in existingPurInvs)
                VoidOrDeleteUnlockedPurchaseInvoice(oldInv.InvId);
            return 0;
        }

        var ordDateParsed = DateTime.ParseExact(ordDateStr, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var todayStr = VnDateTimeHelper.TodayVn.ToString("yyyy-MM-dd");
        var defaultIssuedStr = ordDateStr == todayStr
            ? $"{ordDateStr} {VnDateTimeHelper.NowVn:HH:mm:ss}"
            : $"{ordDateStr} 12:00:00";

        string custName = "";
        if (custId > 0)
        {
            using var cq = Cmd(c, tx, "SELECT COALESCE(name, code, '') FROM customers WHERE id=$c", ("$c", custId));
            custName = cq.ExecuteScalar()?.ToString() ?? "";
        }

        var rawLines = new List<(
            long LineId,
            long ProdId,
            string ProdSku,
            string ProdName,
            bool IsSerialized,
            long Qty,
            long CurCost,
            long CurSupId,
            bool IsCustomCost,
            string Imei,
            string Plate,
            long StockUnitId)>();

        using (var lq = Cmd(c, tx, $@"
            SELECT l.id,
                   l.product_id,
                   COALESCE(p.sku, ''),
                   COALESCE(p.name, ''),
                   COALESCE(p.is_serialized, 0),
                   COALESCE(l.quantity, 1),
                   COALESCE(l.unit_cost_snapshot_vnd, 0),
                   COALESCE(l.supplier_id, 0),
                   COALESCE(l.is_custom_cost, 0),
                   COALESCE(l.imei, ''),
                   COALESCE(l.plate_no, ''),
                   COALESCE(l.stock_unit_id, 0)
            FROM v7_order_lines l
            JOIN products p ON p.id = l.product_id
            WHERE l.order_id = $o {(hasOrdDeleted ? "AND l.deleted_at IS NULL" : "")}
            ORDER BY l.id ASC", ("$o", orderId)))
        using (var lr = lq.ExecuteReader())
        {
            while (lr.Read())
            {
                rawLines.Add((
                    lr.GetInt64(0),
                    lr.GetInt64(1),
                    lr.GetString(2),
                    lr.GetString(3),
                    lr.GetInt64(4) == 1,
                    Math.Max(1, lr.GetInt64(5)),
                    lr.GetInt64(6),
                    lr.GetInt64(7),
                    lr.GetInt64(8) == 1,
                    lr.GetString(9).Trim(),
                    lr.GetString(10).Trim(),
                    lr.GetInt64(11)));
            }
        }

        var billableLines = new List<(
            long LineId,
            long ProdId,
            string ProdSku,
            string ProdName,
            bool IsSerialized,
            long Qty,
            long UnitCostVnd,
            long SupId,
            string Imei,
            string Plate)>();

        bool anyLineUpdated = false;
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();

        foreach (var ln in rawLines)
        {
            // Chốt bảo vệ #2 (Chống trùng công nợ với Nhập kho nội bộ):
            // Bỏ qua ngay nếu thiết bị này từng được nhập kho TNM (có phiếu RECEIVE hoặc stock_units.supplier_id)
            if (ln.StockUnitId > 0)
            {
                var hasWarehouseReceiveOrSup = Scalar(c, tx, @"
                    SELECT CASE
                        WHEN EXISTS (
                            SELECT 1 FROM stock_units u
                            WHERE u.id = $sid AND u.supplier_id IS NOT NULL
                        ) THEN 1
                        WHEN EXISTS (
                            SELECT 1 FROM inventory_transaction_lines tl
                            JOIN inventory_transactions it ON it.id = tl.transaction_id
                            WHERE tl.stock_unit_id = $sid
                              AND it.movement_type = 'RECEIVE'
                              AND tl.deleted_at IS NULL
                              AND it.deleted_at IS NULL
                        ) THEN 1
                        ELSE 0
                    END", ("$sid", ln.StockUnitId)) == 1;
                if (hasWarehouseReceiveOrSup)
                    continue;
            }

            if (!string.IsNullOrWhiteSpace(ln.Imei) && !string.Equals(ln.Imei, "CHỜ-NHẬP-IMEI", StringComparison.OrdinalIgnoreCase))
            {
                var alreadyOnOtherPurchaseInv = Scalar(c, tx, $@"
                    SELECT COUNT(*)
                    FROM invoices i
                    WHERE i.invoice_type IN ('PURCHASE','SUPPLIER')
                      AND COALESCE(i.v7_order_id, 0) <> $o
                      {(hasInvDeleted ? "AND i.deleted_at IS NULL" : "")}
                      AND i.status <> 'VOID'
                      AND (
                          i.notes LIKE '%' || $imei || '%'
                          OR EXISTS (
                              SELECT 1 FROM invoice_lines il
                              WHERE il.invoice_id = i.id
                                {(hasInvDeleted ? "AND il.deleted_at IS NULL" : "")}
                                AND il.description LIKE '%' || $imei || '%'
                          )
                      )", ("$o", orderId), ("$imei", ln.Imei)) > 0;
                if (alreadyOnOtherPurchaseInv)
                    continue;
            }

            var quote = ResolvePartnerOrderSupplierAndCost(
                c, tx, ln.ProdId, ordDateParsed,
                ln.CurSupId > 0 ? ln.CurSupId : null,
                ordInstaller);

            long effSupId = ln.CurSupId > 0 ? ln.CurSupId : (quote.SupplierId ?? 0);
            long effUnitCost = ln.IsCustomCost
                ? ln.CurCost
                : (ln.CurCost > 0 ? ln.CurCost : quote.UnitCostVnd);

            if (effSupId != ln.CurSupId || effUnitCost != ln.CurCost)
            {
                Exec(c, tx, "UPDATE v7_order_lines SET supplier_id=$sup, unit_cost_snapshot_vnd=$cost WHERE id=$lid",
                    ("$sup", effSupId > 0 ? effSupId : null), ("$cost", effUnitCost), ("$lid", ln.LineId));
                anyLineUpdated = true;
            }

            if (effSupId > 0 && effUnitCost > 0 && !IsInternalReturnSupplier(c, tx, effSupId))
            {
                billableLines.Add((ln.LineId, ln.ProdId, ln.ProdSku, ln.ProdName, ln.IsSerialized, ln.Qty, effUnitCost, effSupId, ln.Imei, ln.Plate));
            }
        }

        if (anyLineUpdated)
        {
            var newHeaderCost = Scalar(c, tx, $"SELECT COALESCE(SUM(unit_cost_snapshot_vnd * quantity), 0) FROM v7_order_lines WHERE order_id=$o {(hasOrdDeleted ? "AND deleted_at IS NULL" : "")}", ("$o", orderId));
            Exec(c, tx, "UPDATE v7_orders SET unit_cost_snapshot_vnd=$cost WHERE id=$o", ("$cost", newHeaderCost), ("$o", orderId));
        }

        var validGroups = billableLines
            .GroupBy(x => x.SupId)
            .ToDictionary(g => g.Key, g => g.ToList());

        int createdCount = 0;

        foreach (var (supId, grp) in validGroups)
        {
            var totalSupCost = grp.Sum(x => x.UnitCostVnd * x.Qty);
            var totalSupQty = grp.Sum(x => x.Qty);
            string supName = "";
            using (var sq = Cmd(c, tx, "SELECT COALESCE(name, code, '') FROM suppliers WHERE id=$s", ("$s", supId)))
            {
                supName = sq.ExecuteScalar()?.ToString() ?? $"NCC#{supId}";
            }

            string summaryNote;
            if (grp.Count == 1)
            {
                var first = grp[0];
                var realImei = !string.IsNullOrWhiteSpace(first.Imei) && !string.Equals(first.Imei, "CHỜ-NHẬP-IMEI", StringComparison.OrdinalIgnoreCase)
                    ? first.Imei
                    : "";
                var vehSeg = first.IsSerialized || !string.IsNullOrWhiteSpace(realImei) || !string.IsNullOrWhiteSpace(first.Plate)
                    ? $" ({(!string.IsNullOrWhiteSpace(realImei) ? $"IMEI: {realImei}" : "Chưa nhập IMEI")}{(string.IsNullOrWhiteSpace(first.Plate) ? "" : $" · Biển số: {first.Plate}")})"
                    : $" (SL: {first.Qty})";
                summaryNote = $"Thiết bị Hãng/NCC cấp lắp ({supName}) — Đơn {ordCode} · {first.ProdSku} · {first.ProdName}{vehSeg}{(string.IsNullOrWhiteSpace(custName) ? "" : $" · KH: {custName}")}";
            }
            else
            {
                summaryNote = $"Thiết bị Hãng/NCC cấp lắp ({supName}) — Đơn {ordCode} ({totalSupQty} thiết bị){(string.IsNullOrWhiteSpace(custName) ? "" : $" · KH: {custName}")}";
            }

            static string BuildPartnerLineDesc(string ordCodeVal, (long LineId, long ProdId, string ProdSku, string ProdName, bool IsSerialized, long Qty, long UnitCostVnd, long SupId, string Imei, string Plate) row)
            {
                var realImei = !string.IsNullOrWhiteSpace(row.Imei) && !string.Equals(row.Imei, "CHỜ-NHẬP-IMEI", StringComparison.OrdinalIgnoreCase)
                    ? row.Imei
                    : "";
                if (row.IsSerialized || !string.IsNullOrWhiteSpace(realImei) || !string.IsNullOrWhiteSpace(row.Plate))
                {
                    var imPart = !string.IsNullOrWhiteSpace(realImei) ? $"IMEI: {realImei}" : "IMEI: Chưa nhập IMEI";
                    var plPart = !string.IsNullOrWhiteSpace(row.Plate) ? $" · BS: {row.Plate}" : "";
                    return $"Thiết bị Hãng/NCC cấp lắp ({ordCodeVal}) · {row.ProdSku} — {row.ProdName} · {imPart}{plPart}";
                }
                return $"Thiết bị Hãng/NCC cấp lắp ({ordCodeVal}) · {row.ProdSku} — {row.ProdName}";
            }

            var matchedExisting = existingPurInvs.Where(x => x.SupId == supId).ToList();
            if (matchedExisting.Count > 0)
            {
                var primary = matchedExisting[0];
                foreach (var dup in matchedExisting.Skip(1))
                    VoidOrDeleteUnlockedPurchaseInvoice(dup.InvId);

                if (primary.IsLocked && !isMainDev)
                    continue;

                if (isMainDev)
                    Exec(c, tx, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", primary.InvId));
                else if (hasInvDeleted)
                    Exec(c, tx, "UPDATE invoice_lines SET deleted_at=$now WHERE invoice_id=$i AND deleted_at IS NULL", ("$now", nowIso), ("$i", primary.InvId));
                else
                    Exec(c, tx, "DELETE FROM invoice_lines WHERE invoice_id=$i", ("$i", primary.InvId));

                foreach (var rRow in grp)
                {
                    var lineDesc = BuildPartnerLineDesc(ordCode, rRow);
                    Exec(c, tx, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,$q,$u)",
                        ("$i", primary.InvId), ("$d", lineDesc), ("$p", rRow.ProdId), ("$q", rRow.Qty), ("$u", rRow.UnitCostVnd));
                }

                var paid = Scalar(c, tx, $"SELECT COALESCE(SUM(allocated_vnd),0) FROM payment_allocations WHERE invoice_id=$i {(hasInvDeleted ? "AND deleted_at IS NULL" : "")}", ("$i", primary.InvId));
                var offset = Scalar(c, tx, "SELECT COALESCE(offset_vnd,0) FROM invoices WHERE id=$i", ("$i", primary.InvId));
                var settled = paid + offset;
                if (!isMainDev && settled > 0 && totalSupCost < settled)
                {
                    throw new InvalidOperationException($"Chứng từ công nợ NCC ({supName}) của đơn {ordCode} đã thanh toán / cấn trừ {settled:N0} ₫, không thể điều chỉnh giảm tổng giá trả NCC xuống {totalSupCost:N0} ₫ thấp hơn số tiền đã chi.");
                }
                var nextSt = totalSupCost <= 0 ? "PAID" : (settled <= 0 ? "OPEN" : (settled >= totalSupCost ? "PAID" : "PARTIAL"));
                var keepIssued = !string.IsNullOrWhiteSpace(primary.IssuedAt) && primary.IssuedAt.StartsWith(ordDateStr, StringComparison.Ordinal)
                    ? primary.IssuedAt
                    : defaultIssuedStr;

                Exec(c, tx, @"
                    UPDATE invoices
                    SET supplier_id = $sup,
                        issued_at = $issued,
                        due_at = date($ordAt, '+30 days'),
                        amount_vnd = $amt,
                        status = $st,
                        notes = $notes
                    WHERE id = $i",
                    ("$sup", supId), ("$issued", keepIssued),
                    ("$ordAt", ordDateStr), ("$amt", totalSupCost), ("$st", nextSt), ("$notes", summaryNote), ("$i", primary.InvId));
            }
            else
            {
                var invNo = "LNCC-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
                Exec(c, tx, @"
                    INSERT INTO invoices(invoice_no,invoice_type,supplier_id,v7_order_id,issued_at,due_at,amount_vnd,status,notes)
                    VALUES($no,'PURCHASE',$sup,$ord,$issued,date($ordAt,'+30 days'),$amt,'OPEN',$notes)",
                    ("$no", invNo), ("$sup", supId), ("$ord", orderId),
                    ("$issued", defaultIssuedStr), ("$ordAt", ordDateStr), ("$amt", totalSupCost), ("$notes", summaryNote));
                var newInvId = Scalar(c, tx, "SELECT last_insert_rowid()");

                foreach (var rRow in grp)
                {
                    var lineDesc = BuildPartnerLineDesc(ordCode, rRow);
                    Exec(c, tx, "INSERT INTO invoice_lines(invoice_id,description,product_id,quantity,unit_price_vnd) VALUES($i,$d,$p,$q,$u)",
                        ("$i", newInvId), ("$d", lineDesc), ("$p", rRow.ProdId), ("$q", rRow.Qty), ("$u", rRow.UnitCostVnd));
                }
                createdCount++;
            }
        }

        foreach (var oldInv in existingPurInvs.Where(x => !validGroups.ContainsKey(x.SupId)))
        {
            VoidOrDeleteUnlockedPurchaseInvoice(oldInv.InvId);
        }

        return createdCount;
    }

    /// <summary>
    /// Đồng bộ an toàn Công nợ Phải trả NCC (LNCC-... · PURCHASE) cho các Đơn lắp đặt / Thương mại (SO7 / TM7)
    /// chọn chế độ Hãng / NCC đi lắp &amp; Không trừ tồn kho từ kỳ 01/11/2026 trở đi (>= 2026-11-01).
    /// Tuyệt đối bỏ qua <= 2026-10-31 để bảo toàn chứng từ chốt đầu kỳ T10.
    /// </summary>
    public static (int OrdersSynced, int InvoicesCreated) SyncHistoricalPartnerOrderSupplierDebt(
        SqliteConnection c,
        SqliteTransaction? tx,
        long? recalculateSupplierGroupId = null,
        long? actorId = null,
        bool isMainDev = false)
    {
        EnsureRenewalSupplierSchema(c, tx);
        using var syncScope = AuditRuntime.AllowCompletedOrderSync();

        var ordCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var ti = Cmd(c, tx, "PRAGMA table_info(v7_orders)"))
        using (var tr = ti.ExecuteReader())
        {
            while (tr.Read()) ordCols.Add(tr.GetString(1));
        }
        var hasDeleted = ordCols.Contains("deleted_at");
        var hasParentKg = ordCols.Contains("parent_consignment_order_id");

        var candidateOrders = new List<(long OrdId, string Installer, string ActAt, string CompletedAt, string CreatedAt, bool RecordDebt)>();
        using (var q = Cmd(c, tx, $@"
            SELECT o.id,
                   COALESCE(o.installer, ''),
                   COALESCE(o.activated_at, ''),
                   COALESCE(o.completed_at, ''),
                   COALESCE(o.created_at, ''),
                   COALESCE(o.record_supplier_debt, 1)
            FROM v7_orders o
            WHERE COALESCE(o.order_kind, 'INSTALL') NOT IN ('RENEWAL', 'CONSIGNMENT')
              AND o.status = 'COMPLETED'
              AND COALESCE(o.source, 'INTERNAL') = 'PARTNER'
              AND COALESCE(o.deduct_stock, 1) = 0
              {(hasParentKg ? "AND COALESCE(o.parent_consignment_order_id, 0) = 0" : "")}
              {(hasDeleted ? "AND o.deleted_at IS NULL" : "")}
            ORDER BY o.id ASC"))
        using (var r = q.ExecuteReader())
        {
            while (r.Read())
            {
                candidateOrders.Add((
                    r.GetInt64(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetString(3),
                    r.GetString(4),
                    r.GetInt64(5) == 1));
            }
        }

        string[] dateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy"];
        int ordersSynced = 0;
        int invoicesCreated = 0;

        foreach (var ord in candidateOrders)
        {
            string ordDateStr = "";
            foreach (var rawCand in new[] { ord.ActAt, ord.CompletedAt, ord.CreatedAt })
            {
                if (string.IsNullOrWhiteSpace(rawCand)) continue;
                var cand = rawCand.Trim();
                if (cand.Length >= 10 && DateTime.TryParseExact(cand[..10], dateFormats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d1))
                {
                    ordDateStr = d1.ToString("yyyy-MM-dd");
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(ordDateStr) || string.CompareOrdinal(ordDateStr, RenewalSupplierDebtMinDate) < 0)
                continue;

            var hasLockedInv = Scalar(c, tx, $"SELECT COUNT(*) FROM invoices WHERE v7_order_id=$o {(hasDeleted ? "AND deleted_at IS NULL" : "")} AND COALESCE(is_locked,0)=1", ("$o", ord.OrdId)) > 0;
            if (hasLockedInv && !isMainDev)
                continue;

            if (!ord.RecordDebt)
            {
                SyncPartnerOrderSupplierInvoices(c, tx, ord.OrdId, actorId, isMainDev);
                continue;
            }

            var ordDateParsed = DateTime.ParseExact(ordDateStr, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var hasExistingPurInv = Scalar(c, tx, $@"
                SELECT COUNT(*)
                FROM invoices
                WHERE v7_order_id = $o
                  AND invoice_type = 'PURCHASE'
                  {(hasDeleted ? "AND deleted_at IS NULL" : "")}
                  AND status <> 'VOID'", ("$o", ord.OrdId)) > 0;

            var hasAllocatedPurPayment = Scalar(c, tx, $@"
                SELECT COUNT(*)
                FROM payment_allocations pa
                JOIN invoices inv ON inv.id = pa.invoice_id
                WHERE inv.v7_order_id = $o
                  AND inv.invoice_type = 'PURCHASE'
                  {(hasDeleted ? "AND inv.deleted_at IS NULL AND pa.deleted_at IS NULL" : "")}", ("$o", ord.OrdId)) > 0;

            var lines = new List<(long LineId, long ProdId, long CurCost, long CurSupId, bool IsCustomCost)>();
            using (var lq = Cmd(c, tx, $@"
                SELECT id, product_id, COALESCE(unit_cost_snapshot_vnd, 0), COALESCE(supplier_id, 0), COALESCE(is_custom_cost, 0)
                FROM v7_order_lines
                WHERE order_id = $o {(hasDeleted ? "AND deleted_at IS NULL" : "")}
                ORDER BY id ASC", ("$o", ord.OrdId)))
            using (var lr = lq.ExecuteReader())
            {
                while (lr.Read())
                {
                    lines.Add((lr.GetInt64(0), lr.GetInt64(1), lr.GetInt64(2), lr.GetInt64(3), lr.GetInt64(4) == 1));
                }
            }

            bool orderCostModified = false;
            foreach (var ln in lines)
            {
                var quote = ResolvePartnerOrderSupplierAndCost(
                    c, tx, ln.ProdId, ordDateParsed,
                    ln.CurSupId > 0 ? ln.CurSupId : null,
                    ord.Installer);

                long nextSupId = ln.CurSupId > 0 ? ln.CurSupId : (quote.SupplierId ?? 0);
                long nextCost = ln.CurCost;

                bool belongsToRecalcGroup = false;
                if (recalculateSupplierGroupId is > 0 && nextSupId > 0)
                {
                    belongsToRecalcGroup = Scalar(c, tx, "SELECT COUNT(*) FROM suppliers WHERE id=$s AND group_id=$g",
                        ("$s", nextSupId), ("$g", recalculateSupplierGroupId.Value)) > 0;
                }

                if (!ln.IsCustomCost && !hasAllocatedPurPayment && quote.UnitCostVnd > 0)
                {
                    if (ln.CurCost <= 0 || !hasExistingPurInv || (belongsToRecalcGroup && quote.UnitCostVnd != ln.CurCost))
                    {
                        nextCost = quote.UnitCostVnd;
                    }
                }

                if (nextSupId != ln.CurSupId || nextCost != ln.CurCost)
                {
                    Exec(c, tx, "UPDATE v7_order_lines SET supplier_id=$sup, unit_cost_snapshot_vnd=$cost WHERE id=$lid",
                        ("$sup", nextSupId > 0 ? nextSupId : null), ("$cost", nextCost), ("$lid", ln.LineId));
                    if (nextCost != ln.CurCost)
                        orderCostModified = true;
                }
            }

            if (orderCostModified)
            {
                var newHeaderCost = Scalar(c, tx, $"SELECT COALESCE(SUM(unit_cost_snapshot_vnd * quantity), 0) FROM v7_order_lines WHERE order_id=$o {(hasDeleted ? "AND deleted_at IS NULL" : "")}", ("$o", ord.OrdId));
                Exec(c, tx, "UPDATE v7_orders SET unit_cost_snapshot_vnd=$cost WHERE id=$o", ("$cost", newHeaderCost), ("$o", ord.OrdId));
            }

            var created = SyncPartnerOrderSupplierInvoices(c, tx, ord.OrdId, actorId, isMainDev);
            invoicesCreated += created;
            ordersSynced++;
        }

        return (ordersSynced, invoicesCreated);
    }

    private static void Exec(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(c, tx, sql, args);
        cmd.ExecuteNonQuery();
    }

    private static SqliteCommand Cmd(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    private static long Scalar(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(c, tx, sql, args);
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0);
    }
}
