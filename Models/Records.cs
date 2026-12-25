using TNM.Management.Services;

namespace TNM.Management.Models;

public record DashboardVm(long Products, long Customers, long Stock, long Consigned, long Active, long Due30,
    long OpenOrders, long Unpaid, long Revenue, long Received, long RenewalRevenue);

public record DashboardPeriodPointVm(
    string Key,
    string Label,
    int Year,
    int? Month,
    long OrderCount,
    long SaleRevenueVnd,
    long RenewalRevenueVnd,
    long TotalRevenueVnd,
    long ReceivedVnd,
    long CogsVnd,
    long OperatingExpenseVnd,
    long NetProfitVnd,
    long SupplierOrderCount,
    long SupplierTotalVnd);

public record DashboardCostSliceVm(
    string Code,
    string Label,
    long AmountVnd,
    double ShareOfRevenuePct);

public record DashboardCustomerRenewalShareVm(
    long CustomerId,
    string CustomerName,
    long RenewalTurns,
    long DistinctDevices,
    long AmountVnd,
    double ShareTurnsPct,
    double ShareAmountPct);

public record DashboardReasonShareVm(
    string ReasonName,
    long DeviceCount,
    double ShareOfCancelledPct,
    double ShareOfPoolPct);

public record ExecutiveDashboardVm(
    List<int> AvailableYears,
    int? SelectedYear,
    int? SelectedMonth,
    string PeriodLabel,
    int ChartYear,
    List<DashboardPeriodPointVm> MonthlySeries,
    List<DashboardPeriodPointVm> YearlySeries,
    // Doanh thu, Giá vốn & Lãi ròng kỳ đang chọn
    long SaleRevenueVnd,
    long RenewalRevenueVnd,
    long TotalRevenueVnd,
    long SaleCogsVnd,
    long RenewalCogsVnd,
    long TotalCogsVnd,
    long OperatingExpenseVnd,
    long TotalCostsVnd,
    long NetProfitVnd,
    List<DashboardCostSliceVm> OperatingExpenseItems,
    // Quản lý tổng tiền Khách hàng & Nhà cung cấp kỳ đang chọn
    long CustomerOrderCount,
    long CustomerSaleOrderCount,
    long CustomerRenewalOrderCount,
    long CustomerTotalVnd,
    long CustomerPaidVnd,
    long CustomerBalanceVnd,
    long SupplierOrderCount,
    long SupplierPurchaseOrderCount,
    long SupplierRenewalOrPartnerCount,
    long SupplierTotalVnd,
    long SupplierPaidVnd,
    long SupplierBalanceVnd,
    // Tổng tỉ lệ thiết bị, tỉ lệ gia hạn theo KH & tỉ lệ từng lý do hủy
    long TotalManagedDevices,
    long ActiveOver30Devices,
    long Due30Devices,
    long Due10Devices,
    long ExpiredDevices,
    long CancelledRenewalDevices,
    long LockedDevices,
    long PreDeclaredDevices,
    long EverRenewedDevices,
    long PeriodRenewalTurns,
    long PeriodRenewalAmountVnd,
    bool CustomerSharesUsingAllTimeFallback,
    List<DashboardCustomerRenewalShareVm> CustomerRenewalShares,
    List<DashboardReasonShareVm> CancelReasonShares);

public record FinancialPeriodColVm(
    string Key,
    string Label,
    int Year,
    int Month);

public record FinancialStatementLineVm(
    string Code,
    string Label,
    int Level,
    bool IsMajor,
    bool IsHighlightNet,
    long[] MonthValues,
    long TotalValue);

public record FinancialDetailEntryVm(
    string PeriodLabel,
    string OccurredAt,
    string SectionLabel,
    string LineLabel,
    string DocCode,
    string PartnerName,
    long AmountVnd,
    string Note);

public record FinancialIncomeStatementVm(
    List<int> AvailableYears,
    int SelectedYear,
    int? SelectedMonth,
    string ScopeMode,
    string BranchName,
    string GeneratedAtDisplay,
    List<FinancialPeriodColVm> Columns,
    List<FinancialStatementLineVm> Lines,
    List<FinancialDetailEntryVm> DetailEntries);

public record SalesReturnVm(
    long Id,
    string ReturnCode,
    long OrderId,
    string OrderCode,
    long OrderLineId,
    long CustomerId,
    string CustomerName,
    long ProductId,
    string ProductSku,
    string ProductName,
    long? WarehouseId,
    string WarehouseName,
    string Imei,
    long Quantity,
    long UnitSalePriceVnd,
    long ReturnAmountVnd,
    long UnitCostVnd,
    long ReturnCogsVnd,
    long ReturnFeeVnd,
    bool RestockToWarehouse,
    string SettlementMode,
    string RefundMethod,
    string Reason,
    string ReturnedAt,
    string CreatedByName)
{
    public long NetCustomerCreditVnd => Math.Max(0, ReturnAmountVnd - ReturnFeeVnd);
    public string ReturnedAtDisplay => VnDateTimeHelper.FormatDisplay(ReturnedAt, false);
}

public record StockWriteOffVm(
    long Id,
    string WriteOffCode,
    long WarehouseId,
    string WarehouseName,
    long ProductId,
    string ProductSku,
    string ProductName,
    bool IsSerialized,
    string Imei,
    long Quantity,
    long UnitCostVnd,
    long TotalCostVnd,
    string SourceType,
    long? StockCountId,
    string Reason,
    string OccurredAt,
    string CreatedByName)
{
    public string OccurredAtDisplay => VnDateTimeHelper.FormatDisplay(OccurredAt, false);
    public string SourceDisplay => SourceType == "STOCK_COUNT" ? "Kiểm kê hao hụt kho" : "Phiếu xuất hủy hàng hỏng";
}

public record SupplierPayableAllocationVm(
    long PaymentId,
    string PaymentNo,
    string PaidAt,
    string PaidAtDisplay,
    string PaidPeriodKey,
    string PaidPeriodLabel,
    string Method,
    string MethodLabel,
    long AmountVnd,
    string CategoryName,
    string Notes,
    string ItemKind);

public record SupplierPayableDocVm(
    long InvoiceId,
    string InvoiceNo,
    string PayableKindCode,
    string PayableKindLabel,
    string IssuedAt,
    string IssuedAtDisplay,
    string PeriodKey,
    string PeriodLabel,
    string DueAtDisplay,
    string RefOrderCode,
    long TotalVnd,
    long PaidVnd,
    long BalanceVnd,
    string Status,
    bool IsLocked,
    string ItemSummary,
    string Notes,
    List<InvoiceLineVm> Lines,
    List<SupplierPayableAllocationVm> Settlements);

public record SupplierPaymentEntryVm(
    long PaymentId,
    string PaymentNo,
    string PaidAt,
    string PaidAtDisplay,
    string PeriodKey,
    string PeriodLabel,
    string Method,
    string MethodLabel,
    long AmountVnd,
    string PaymentSourceKind,
    long? ForInvoiceId,
    string ForInvoiceNo,
    string ForInvoicePeriodLabel,
    string ForPayableKindLabel,
    string CategoryName,
    string Notes);

public record SupplierMonthlyLedgerVm(
    string PeriodKey,
    string PeriodLabel,
    long OpeningDebtVnd,
    long IncurredPurchaseVnd,
    long IncurredServiceCostVnd,
    long IncurredTotalVnd,
    long PaidForDebtInMonthVnd,
    long DirectExpenseInMonthVnd,
    long ClosingCumulativeDebtVnd,
    long UnpaidOfThisMonthDocsVnd,
    List<SupplierPayableDocVm> PayablesInMonth,
    List<SupplierPaymentEntryVm> PaymentsInMonth);

public record SupplierLedgerDetailVm(
    long SupplierId,
    string SupplierCode,
    string SupplierName,
    string GroupName,
    string Phone,
    string TaxCode,
    string Address,
    string BankName,
    string BankAccountHolder,
    string BankAccountNumber,
    long TotalPayableVnd,
    long TotalPurchaseVnd,
    long TotalRenewalAndPartnerVnd,
    long TotalPaidDebtVnd,
    long TotalDirectOutVnd,
    long TotalRemainingDebtVnd,
    long PaidCashVnd,
    long PaidBankVnd,
    long PaidOffsetOrSettleVnd,
    List<SupplierMonthlyLedgerVm> Months,
    List<SupplierPayableDocVm> AllPayables,
    List<SupplierPaymentEntryVm> AllPayments);

public record CustomerReceivableSettlementVm(
    long PaymentId,
    string PaymentNo,
    string PaidAt,
    string PaidAtDisplay,
    string PaidPeriodKey,
    string PaidPeriodLabel,
    string Method,
    string MethodLabel,
    long AmountVnd,
    string CategoryName,
    string Notes,
    string ItemKind);

public record CustomerReceivableDocVm(
    long InvoiceId,
    string InvoiceNo,
    string ReceivableKindCode,
    string ReceivableKindLabel,
    string IssuedAt,
    string IssuedAtDisplay,
    string PeriodKey,
    string PeriodLabel,
    string DueAtDisplay,
    long? RefOrderId,
    string RefOrderCode,
    long TotalVnd,
    long PaidVnd,
    long BalanceVnd,
    string Status,
    bool IsLocked,
    string ItemSummary,
    string Notes,
    List<InvoiceLineVm> Lines,
    List<CustomerReceivableSettlementVm> Settlements);

public record CustomerPaymentEntryVm(
    long PaymentId,
    string PaymentNo,
    string Direction,
    string PaidAt,
    string PaidAtDisplay,
    string PeriodKey,
    string PeriodLabel,
    string Method,
    string MethodLabel,
    long AmountVnd,
    string EntrySourceKind,
    long? ForInvoiceId,
    string ForInvoiceNo,
    string ForInvoicePeriodLabel,
    string ForReceivableKindLabel,
    string RefOrderCode,
    string CategoryName,
    string Notes);

public record CustomerOrderLineItemVm(
    long LineId,
    string ProductSku,
    string ProductName,
    bool IsSerialized,
    long Quantity,
    long UnitPriceVnd,
    long LineTotalVnd,
    string Imei,
    string PlateNo,
    string ConsignmentStatus,
    string ConsumedByOrderCode,
    string PrevExpiry,
    string NewExpiry);

public record CustomerOrderItemVm(
    long OrderId,
    string OrderCode,
    string OrderKind,
    string OrderKindLabel,
    string Status,
    string StatusLabel,
    string Source,
    bool DeductStock,
    string OccurredAt,
    string OccurredAtDisplay,
    string PeriodKey,
    string PeriodLabel,
    string SellerDisplay,
    string InstallerDisplay,
    string ContactOrPlateSummary,
    long TotalQty,
    long OrderAmountVnd,
    string ParentConsignmentCode,
    long ConsignmentHeldQty,
    long ConsignmentInstalledQty,
    long ConsignmentReturnedQty,
    int LinkedInvoiceCount,
    string LinkedInvoiceNos,
    long InvoicedTotalVnd,
    long InvoicedPaidVnd,
    long InvoicedBalanceVnd,
    string SalesReturnSummary,
    string Notes,
    List<CustomerOrderLineItemVm> Lines);

public record CustomerMonthlyLedgerVm(
    string PeriodKey,
    string PeriodLabel,
    long OpeningDebtVnd,
    long IncurredSaleVnd,
    long IncurredRenewalVnd,
    long IncurredTotalVnd,
    long CollectedForDebtInMonthVnd,
    long DirectInInMonthVnd,
    long DirectOutRefundInMonthVnd,
    long ClosingCumulativeDebtVnd,
    long UnpaidOfThisMonthDocsVnd,
    List<CustomerReceivableDocVm> ReceivablesInMonth,
    List<CustomerPaymentEntryVm> PaymentsInMonth,
    List<CustomerOrderItemVm> OrdersInMonth);

public record CustomerLedgerDetailVm(
    long CustomerId,
    string CustomerCode,
    string CustomerName,
    string RepresentativeName,
    string FullGroupName,
    string Phone,
    string Address,
    string SellerDisplay,
    long ActiveDeviceCount,
    long TotalIncurredVnd,
    long TotalSaleAndOpeningVnd,
    long TotalRenewalVnd,
    long TotalCollectedDebtVnd,
    long TotalDirectInVnd,
    long TotalDirectOutRefundVnd,
    long TotalRemainingDebtVnd,
    long CollectedCashVnd,
    long CollectedBankVnd,
    long CollectedOffsetOrSettleVnd,
    int TotalOrderCount,
    int CompletedOrderCount,
    int ProcessingOrderCount,
    int ConsignmentOrderCount,
    List<CustomerMonthlyLedgerVm> Months,
    List<CustomerReceivableDocVm> AllReceivables,
    List<CustomerPaymentEntryVm> AllPayments,
    List<CustomerOrderItemVm> AllOrders);
public record ProductVm(long Id, string Sku, string Name, string Group, long Cost, long Renewal,
    long Installation, int WarrantyMonths, bool IsSerialized, long StockInHand = 0, string Kind = "GOODS");
public record CustomerVm(long Id, string Code, string Name, string Group, string Source, string Phone, string Address = "", string RepresentativeName = "", long? SellerId = null)
{
    public string B2BDisplayName => string.IsNullOrWhiteSpace(RepresentativeName) ? Name : $"{Name} (ĐD: {RepresentativeName})";
}
public record StockVm(long Id, string Imei, string Sku, string Product, string Status, string Holder, string UpdatedAt, long ProductId, long? WarehouseId = null, string Notes = "");
public record ProductStockSummaryVm(long ProductId, string Sku, string ProductName, bool IsSerialized, string Kind, long InStockQty, long ConsignedOrTechQty, long InstalledQty, long CompletedOrderCount = 0);
public record ProductImeiDetailVm(
    long StockUnitId,
    string Imei,
    string Status,
    string Holder,
    string PlateNo,
    string OrderCode,
    string ReceiveCode,
    string ActivatedAt,
    string ExpiresAt,
    string UpdatedAt,
    bool IsPendingImeiSlot,
    string Notes,
    long? WarehouseId = null,
    bool HasCompletedOrder = false);
public record ProductQtyLocationVm(
    string WarehouseCode,
    string WarehouseName,
    string LocationCode,
    string LocationName,
    long Quantity,
    long WarehouseId = 0,
    long LocationId = 0);
public record ProductQtyMovementVm(
    long Id,
    string OccurredAt,
    string DocumentNo,
    string WarehouseName,
    string LocationName,
    long DeltaQty,
    string MovementType,
    string OrderCode,
    string Note,
    long WarehouseId = 0,
    long LocationId = 0,
    string OrderStatus = "",
    bool IsCompletedOrder = false);
public record ProductActionLogVm(
    string OccurredAt,
    string ActorDisplay,
    string Category,
    string ActionLabel,
    string TargetCode,
    string Details);
public record ProductCascadeImpactVm(
    long ProductId,
    string Sku,
    string ProductName,
    bool IsSerialized,
    long StockUnitCount,
    long QuantityMovementCount,
    long InventoryTxCount,
    long OrderCount,
    long CompletedOrderCount,
    long ActivationCount,
    long RenewalCount,
    long InvoiceCount,
    long PaymentCount);
public record RenewalCancelReasonVm(
    long Id,
    string Code,
    string Name,
    string Description,
    int SortOrder,
    bool IsActive,
    long UsageCount = 0);

public record CancelledRenewalLogVm(
    long Id,
    long ActivationId,
    string Action,
    string Imei,
    string Plate,
    string DeviceLabel,
    string Sku,
    string CustomerName,
    string OwnerName,
    string OwnerPhone,
    string ExpiresAt,
    long? ReasonId,
    string ReasonText,
    string Note,
    string OccurredAt,
    string ActorName,
    bool IsCurrentlyCancelled);

public record DeviceVm(long ActivationId, string Imei, string Sku, string Customer, string Plate,
    string ActivatedAt, string ExpiresAt, long CustomerId, long ProductId, string VinNo = "", string OrderCode = "", string ContactName = "", long? SellerId = null, string SellerName = "",
    string DeviceTypeLabel = "", string AgencyName = "", string OwnerName = "", string OwnerPhone = "", string Status = "ACTIVE", string LastRenewedAt = "", long RenewalCount = 0, long RenewalPriceVnd = 0,
    bool IsPreDeclared = false, string LastRenewalOrderCode = "", long? InstallOrderId = null, string Notes = "",
    bool IsRenewalCancelled = false, long? CancelReasonId = null, string CancelReason = "", string CancelledRenewalAt = "", string CancelledRenewalByName = "")
{
    public bool HasInstallOrder => !string.IsNullOrWhiteSpace(OrderCode) || InstallOrderId is > 0;
    public string DisplayImei => IsPreDeclared || Imei.StartsWith("CHO-LAP-", StringComparison.OrdinalIgnoreCase) ? "Chưa gắn IMEI" : Imei;
    public string EffectiveCancelReason => IsRenewalCancelled ? (CancelReason ?? "") : "";
    public string CancelledRenewalAtDisplay => string.IsNullOrWhiteSpace(CancelledRenewalAt) ? "—" : VnDateTimeHelper.FormatDisplay(CancelledRenewalAt, false);
}
public record DeletedDeviceVm(
    long ActivationId,
    string Imei,
    string Sku,
    string DeviceTypeLabel,
    string Plate,
    string CustomerName,
    string OwnerName,
    string OwnerPhone,
    string ActivatedAt,
    string ExpiresAt,
    string DeletedAt,
    string DeletedByName,
    string DeletedSummary);
public record DeviceImportResultVm(int TotalRows, int UpdatedExisting, int InsertedNew, int SkippedInvalid, string SummaryMessage);
public record OrderSnapshotLineVm(
    string Sku,
    string SubDocOrTime,
    string ItemName,
    string DetailNote,
    long Quantity,
    long UnitPriceVnd)
{
    public long LineTotalVnd => Quantity * UnitPriceVnd;

    public static OrderSnapshotLineVm FromDescription(string? rawSku, string? rawDescription, long quantity, long unitPrice)
    {
        var sku = (rawSku ?? "").Trim();
        if (sku == "—") sku = "";
        var desc = (rawDescription ?? "").Trim();
        var subDocOrTime = "";

        if (desc.StartsWith('['))
        {
            var closeIdx = desc.IndexOf(']');
            if (closeIdx > 1)
            {
                subDocOrTime = desc[1..closeIdx].Trim();
                desc = desc[(closeIdx + 1)..].Trim();
            }
        }

        string itemName;
        string detailNote = "";

        var dashIdx = desc.IndexOf(" — ", StringComparison.Ordinal);
        if (dashIdx > 0)
        {
            itemName = desc[..dashIdx].Trim();
            detailNote = desc[(dashIdx + 3)..].Trim();
        }
        else if (desc.StartsWith("Gia hạn", StringComparison.OrdinalIgnoreCase) && desc.Contains("(IMEI:", StringComparison.OrdinalIgnoreCase))
        {
            var parenIdx = desc.IndexOf("(IMEI:", StringComparison.OrdinalIgnoreCase);
            itemName = desc[..parenIdx].Trim().TrimEnd('·', ' ');
            detailNote = desc[parenIdx..].Trim();
        }
        else if (desc.Contains(" · IMEI:", StringComparison.OrdinalIgnoreCase))
        {
            var imeiIdx = desc.IndexOf(" · IMEI:", StringComparison.OrdinalIgnoreCase);
            itemName = desc[..imeiIdx].Trim();
            detailNote = desc[(imeiIdx + 3)..].Trim();
        }
        else
        {
            itemName = desc;
        }

        // Bóc mã SKU ở cuối tên mặt hàng nếu trùng hoặc nếu cột SKU đang trống: VD "Sim 5G79 (30 ngày) (SP000062)"
        if (itemName.EndsWith(')'))
        {
            var lastOpen = itemName.LastIndexOf('(');
            if (lastOpen > 0)
            {
                var trailingCode = itemName[(lastOpen + 1)..^1].Trim();
                if (!string.IsNullOrWhiteSpace(trailingCode) && trailingCode.Length <= 22 && !trailingCode.Contains(' '))
                {
                    if (string.IsNullOrWhiteSpace(sku))
                        sku = trailingCode;
                    if (string.Equals(sku, trailingCode, StringComparison.OrdinalIgnoreCase))
                        itemName = itemName[..lastOpen].Trim();
                }
            }
        }

        if (string.IsNullOrWhiteSpace(itemName))
            itemName = string.IsNullOrWhiteSpace(sku) ? "Mặt hàng / Dịch vụ" : sku;

        return new OrderSnapshotLineVm(sku, subDocOrTime, itemName, detailNote, quantity, unitPrice);
    }
}

public record InvoiceLineVm(long Id, long InvoiceId, string Description, string ProductSku, long Quantity, long UnitPrice)
{
    public long LineTotal => Quantity * UnitPrice;
    public OrderSnapshotLineVm Parsed => OrderSnapshotLineVm.FromDescription(ProductSku, Description, Quantity, UnitPrice);
}
public record PaymentRowVm(long Id, string PaymentNo, string Direction, string Method, long Amount, string InvoiceNo, string InvoiceType, string Partner, string PaidAt, string Notes = "", long BalanceAfterMethodVnd = 0, long BalanceAfterTotalVnd = 0, long? InvoiceId = null, bool IsLocked = false, long? CategoryId = null, string CategoryName = "")
{
    public DateTime? TimestampDt => VnDateTimeHelper.ParseDbTimestamp(PaidAt, false);
    public string DisplayTimestamp => VnDateTimeHelper.FormatDisplay(PaidAt, false);
    public string PeriodKey => TimestampDt.HasValue ? TimestampDt.Value.ToString("yyyy-MM") : (!string.IsNullOrWhiteSpace(PaidAt) && PaidAt.Length >= 7 && PaidAt[4] == '-' ? PaidAt[..7] : DateTime.Today.ToString("yyyy-MM"));
    public int PeriodYear => TimestampDt?.Year ?? (PeriodKey.Length >= 4 && int.TryParse(PeriodKey[..4], out var y) ? y : DateTime.Today.Year);
    public int PeriodMonth => TimestampDt?.Month ?? (PeriodKey.Length >= 7 && int.TryParse(PeriodKey[5..7], out var m) ? m : DateTime.Today.Month);
    public string PeriodLabel => $"Tháng {PeriodMonth:D2}/{PeriodYear}";
}
public record CashBookSummaryVm(
    long TotalInVnd,
    long TotalOutVnd,
    long TotalBalanceVnd,
    long CashInVnd,
    long CashOutVnd,
    long CashBalanceVnd,
    long BankInVnd,
    long BankOutVnd,
    long BankBalanceVnd,
    long CustomerReceivedVnd,
    long SupplierPaidVnd,
    long OtherPaidVnd);

public record ExpenseCategoryVm(
    long Id,
    string Code,
    string Name,
    string GroupName,
    string TargetEntity,
    string DefaultNote,
    int SortOrder,
    bool IsSystem,
    bool IsActive,
    long VoucherCount = 0,
    long TotalAmountVnd = 0,
    string Direction = "OUT")
{
    public bool IsIncome => Direction == "IN";
    public string DirectionLabel => Direction == "IN" ? "Khoản Thu (+)" : "Khoản Chi (−)";
    public string TargetEntityLabel => TargetEntity switch
    {
        "SUPPLIER" => "Nhà cung cấp",
        "INSTALLER" => "Kỹ thuật / Nhân sự",
        "SELLER" => "Nhân viên bán hàng",
        "CUSTOMER" => "Khách hàng / HTX",
        _ => "Tự do / Vận hành"
    };
}

public record ExpenseVoucherVm(
    long Id,
    string PaymentNo,
    string PaidAt,
    string Method,
    long AmountVnd,
    long? CategoryId,
    string CategoryCode,
    string CategoryName,
    string CategoryGroup,
    string PayeeName,
    string LinkedEntityLabel,
    long? SupplierId,
    long? CustomerId,
    long? SellerId,
    long? EmployeeId,
    long? OrderId,
    string OrderCode,
    long? InvoiceId,
    string InvoiceNo,
    string InvoiceType,
    string ReferenceDoc,
    string Notes,
    bool IsLocked,
    string CreatedByName,
    string Direction = "OUT")
{
    public bool IsIncome => Direction == "IN";
    public string DirectionLabel => Direction == "IN" ? "Phiếu Thu (+)" : "Phiếu Chi (−)";
    public DateTime? TimestampDt => VnDateTimeHelper.ParseDbTimestamp(PaidAt, false);
    public string DisplayTimestamp => VnDateTimeHelper.FormatDisplay(PaidAt, false);
    public string PeriodKey => TimestampDt.HasValue ? TimestampDt.Value.ToString("yyyy-MM") : (!string.IsNullOrWhiteSpace(PaidAt) && PaidAt.Length >= 7 && PaidAt[4] == '-' ? PaidAt[..7] : VnDateTimeHelper.TodayVn.ToString("yyyy-MM"));
    public int PeriodYear => TimestampDt?.Year ?? VnDateTimeHelper.TodayVn.Year;
    public int PeriodMonth => TimestampDt?.Month ?? VnDateTimeHelper.TodayVn.Month;
    public string PeriodLabel => $"Tháng {PeriodMonth:D2}/{PeriodYear}";
    public string MethodLabel => Method == "CASH" ? "Quỹ Tiền mặt" : "Quỹ Ngân hàng";
    public bool MatchesRange(DateTime? from, DateTime? to) => (!from.HasValue && !to.HasValue) || VnDateTimeHelper.InRange(TimestampDt, from, to);
}
public record PartnerDebtSummaryVm(
    string CategoryCode,
    string CategoryLabel,
    string PartnerCode,
    string PartnerName,
    string SubInfo,
    long InvoiceCount,
    long TotalIncurredVnd,
    long TotalPaidVnd,
    long RemainingDebtVnd,
    string PeriodKey = "",
    string PeriodLabel = "",
    long CarryOverOldDebtVnd = 0)
{
    public long CumulativeRemainingVnd => CarryOverOldDebtVnd + RemainingDebtVnd;
    public int PeriodYear => !string.IsNullOrWhiteSpace(PeriodKey) && PeriodKey.Length >= 4 && int.TryParse(PeriodKey[..4], out var y) ? y : 0;
    public int PeriodMonth => !string.IsNullOrWhiteSpace(PeriodKey) && PeriodKey.Length >= 7 && int.TryParse(PeriodKey[5..7], out var m) ? m : 0;
}
public record InvoiceSettlementItemVm(
    string ItemKind,
    long PaymentId,
    long AllocationId,
    string PaymentNo,
    string Direction,
    string Method,
    long AmountVnd,
    string PaidAt,
    string CategoryName,
    string Notes,
    bool IsPaymentLocked);

public record InvoiceVm(long Id, string Code, string Type, string Customer, long Total, long Paid,
    string Status, string CreatedAt, string DueAt, string Notes = "", string RefCode = "", List<InvoiceLineVm>? Lines = null,
    bool IsLocked = false, string LockedAt = "", long? RenewalId = null, string CombinedImeiAndPlate = "",
    long OffsetVnd = 0, long AllocatedPaidVnd = 0)
{
    public long Balance => Total - Paid;
    public long ManualZeroSettledVnd => Math.Max(0, Paid - AllocatedPaidVnd - OffsetVnd);
    public bool IsReceivable => Type is "SALE" or "RENEWAL";
    public DateTime? TimestampDt => VnDateTimeHelper.ParseDbTimestamp(CreatedAt, false);
    public string DisplayTimestamp => VnDateTimeHelper.FormatDisplay(CreatedAt, false);
    public string DisplayDueDate => VnDateTimeHelper.FormatDateOnly(DueAt);
    public string PeriodKey => TimestampDt.HasValue ? TimestampDt.Value.ToString("yyyy-MM") : (!string.IsNullOrWhiteSpace(CreatedAt) && CreatedAt.Length >= 7 && CreatedAt[4] == '-' ? CreatedAt[..7] : VnDateTimeHelper.TodayVn.ToString("yyyy-MM"));
    public int PeriodYear => TimestampDt?.Year ?? (PeriodKey.Length >= 4 && int.TryParse(PeriodKey[..4], out var y) ? y : VnDateTimeHelper.TodayVn.Year);
    public int PeriodMonth => TimestampDt?.Month ?? (PeriodKey.Length >= 7 && int.TryParse(PeriodKey[5..7], out var m) ? m : VnDateTimeHelper.TodayVn.Month);
    public string PeriodLabel => $"Tháng {PeriodMonth:D2}/{PeriodYear}";

    public bool MatchesRange(DateTime? from, DateTime? to)
    {
        if (!from.HasValue && !to.HasValue) return true;
        if (VnDateTimeHelper.InRange(TimestampDt, from, to)) return true;
        if ((Code.StartsWith("HD-KH", StringComparison.OrdinalIgnoreCase) || Code.StartsWith("NK-NCC", StringComparison.OrdinalIgnoreCase)) && Lines is { Count: > 1 })
        {
            return Lines.Any(l =>
            {
                var ldt = VnDateTimeHelper.TryExtractLineTimestamp(l.Description, null);
                return ldt.HasValue && VnDateTimeHelper.InRange(ldt, from, to);
            });
        }
        return false;
    }
}
public record LedgerVm(long Id, string At, string Type, string Sku, string Imei, string Target, string Actor, string Notes = "");
public record AuditVm(long Id, string At, string Actor, string Action, string Entity, string Details);
public record RenewalVm(long Id, string Imei, string Source, string StartDate, string EndDate, long Price, string PaymentMethod,
    long? SellerId = null, string SellerName = "", string CustomerName = "", string PlateNo = "",
    long ActivationId = 0, string PreviousExpiry = "", bool IsLocked = false, string LockedAt = "", string InvoiceNo = "", long? InvoiceId = null,
    string DeviceName = "", string ProductSku = "", string OrderCode = "", long? OrderId = null, int DurationMonths = 12, string Notes = "");
public record SellerChoiceVm(long Id, string Code, string Name, string Phone, string Department, long OrderCommissionVnd, long RenewalCommissionVnd)
{
    public string DisplayLabel => $"{Code} — {Name}";
}
public record CompletedOrderSnapshotVm(
    long OrderId,
    string OrderCode,
    string CompletedAt,
    string ActivatedAt,
    string CustomerCode,
    string CustomerName,
    string ContactName,
    long? SellerId,
    string SellerDisplay,
    string ProductSummary,
    long TotalQty,
    long RevenueSnapshotVnd,
    long CostSnapshotVnd,
    long InstallerFeeSnapshotVnd,
    string InstallerDisplay,
    bool DeductStock,
    string InvoiceNo,
    string InvoiceStatus,
    string OrderStatus = "COMPLETED",
    List<OrderSnapshotLineVm>? Lines = null,
    string Notes = "")
{
    public long GrossProfitSnapshotVnd => RevenueSnapshotVnd - CostSnapshotVnd - InstallerFeeSnapshotVnd;
    public bool IsLocked => OrderStatus is "COMPLETED" or "ACTIVATION_BATCH";
    public DateTime? TimestampDt => VnDateTimeHelper.ParseDbTimestamp(!string.IsNullOrWhiteSpace(CompletedAt) ? CompletedAt : ActivatedAt, false);
    public string DisplayTimestamp => VnDateTimeHelper.FormatDisplay(!string.IsNullOrWhiteSpace(CompletedAt) ? CompletedAt : ActivatedAt, false);
    public string DisplayActivatedDate => !string.IsNullOrWhiteSpace(ActivatedAt) ? VnDateTimeHelper.FormatDateOnly(ActivatedAt) : DisplayTimestamp;
    public string PeriodKey => TimestampDt.HasValue ? TimestampDt.Value.ToString("yyyy-MM") : VnDateTimeHelper.TodayVn.ToString("yyyy-MM");
    public int PeriodYear => TimestampDt?.Year ?? VnDateTimeHelper.TodayVn.Year;
    public int PeriodMonth => TimestampDt?.Month ?? VnDateTimeHelper.TodayVn.Month;
}
public record SellerPeriodStatVm(
    long SellerId,
    string SellerCode,
    string SellerName,
    string Phone,
    string Department,
    long OrderCommissionRateVnd,
    long RenewalCommissionRateVnd,
    long CompletedOrderCount,
    long CompletedDeviceQty,
    long OrderRevenueSnapshotVnd,
    long OrderCostSnapshotVnd,
    long OrderInstallerFeeSnapshotVnd,
    long RenewalCount,
    long RenewalRevenueSnapshotVnd,
    long InvoicedCommissionVnd,
    string Notes = "")
{
    public long OrderGrossProfitVnd => OrderRevenueSnapshotVnd - OrderCostSnapshotVnd - OrderInstallerFeeSnapshotVnd;
    public long TotalRevenueVnd => OrderRevenueSnapshotVnd + RenewalRevenueSnapshotVnd;
    public long EstimatedOrderCommissionVnd => CompletedDeviceQty * OrderCommissionRateVnd;
    public long EstimatedRenewalCommissionVnd => RenewalCount * RenewalCommissionRateVnd;
    public long TotalEstimatedCommissionVnd => EstimatedOrderCommissionVnd + EstimatedRenewalCommissionVnd;
}

public sealed class PagerState
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;

    public int PageCount(int totalCount) => Math.Max(1, (Math.Max(0, totalCount) + PageSize - 1) / Math.Max(1, PageSize));
    public int CurrentPage(int totalCount) => Math.Clamp(Page, 1, PageCount(totalCount));
    public int StartIndex(int totalCount) => (CurrentPage(totalCount) - 1) * PageSize;
    public void Reset() => Page = 1;

    public List<(int Stt, T Item)> Slice<T>(IEnumerable<T> source, out int totalCount)
    {
        var list = source as IReadOnlyList<T> ?? source.ToList();
        totalCount = list.Count;
        var start = StartIndex(totalCount);
        var count = Math.Min(PageSize, Math.Max(0, totalCount - start));
        var result = new List<(int Stt, T Item)>(count);
        for (var i = 0; i < count; i++)
            result.Add((start + i + 1, list[start + i]));
        return result;
    }
}
