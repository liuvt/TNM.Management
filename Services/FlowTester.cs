using Microsoft.Data.Sqlite;
using Microsoft.Extensions.FileProviders;
using TNM.Management.Security;

namespace TNM.Management.Services;

public sealed record FlowTestStep(int Number, string Category, string Name, bool Passed, string Detail, long DurationMs);
public sealed record FlowTestReport(bool AllPassed, int Total, int Passed, int Failed, long TotalDurationMs, List<FlowTestStep> Steps);

/// <summary>
/// Bộ kiểm thử tự động toàn diện (End-to-End Flow Tester) trên môi trường sandbox tạm thời.
/// Tuyệt đối không chạm vào database thật App_Data/tnm-local.db.
/// </summary>
public static class FlowTester
{
    private sealed class TempHostEnv : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "TNM.Management.Test";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    public static FlowTestReport RunAll(string projectRoot)
    {
        var steps = new List<FlowTestStep>();
        var totalSw = System.Diagnostics.Stopwatch.StartNew();
        var tempDir = Path.Combine(Path.GetTempPath(), "tnm-flow-test-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(Path.Combine(tempDir, "Data"));
        Directory.CreateDirectory(Path.Combine(tempDir, "App_Data"));

        try
        {
            // Sao chép schema.sql và seed_empty.sql sang sandbox
            File.Copy(Path.Combine(projectRoot, "Data", "schema.sql"), Path.Combine(tempDir, "Data", "schema.sql"), true);
            File.Copy(Path.Combine(projectRoot, "Data", "seed_empty.sql"), Path.Combine(tempDir, "Data", "seed_empty.sql"), true);
            File.Copy(Path.Combine(projectRoot, "Data", "seed.sql"), Path.Combine(tempDir, "Data", "seed.sql"), true);

            var env = new TempHostEnv { ContentRootPath = tempDir };
            var db = new DemoDb(env);
            var v7Orders = new V7Orders(env);
            var catalog = new InputCatalog(env);
            var productMaster = new ProductMaster(env);
            var ops = new V6Ops(env);
            var auth = new AuthRepository(env);
            var audit = new AuditTrail(env);
            var deviceImporter = new DeviceImportService(env);
            var dbPath = Path.Combine(tempDir, "App_Data", "tnm-local.db");

            int stepNo = 0;
            void Step(string category, string name, Func<string> action)
            {
                stepNo++;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var detail = action();
                    sw.Stop();
                    steps.Add(new FlowTestStep(stepNo, category, name, true, detail, sw.ElapsedMilliseconds));
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    steps.Add(new FlowTestStep(stepNo, category, name, false, ex.Message, sw.ElapsedMilliseconds));
                }
            }

            static void Assert(bool condition, string message)
            {
                if (!condition) throw new InvalidOperationException(message);
            }

            static void AssertThrows(Action action, string expectedReason)
            {
                try
                {
                    action();
                }
                catch
                {
                    return;
                }
                throw new InvalidOperationException($"Mong đợi chặn lỗi ({expectedReason}) nhưng thao tác vẫn đi qua.");
            }

            long ownerId = 1, staffUserId = 0;
            long supGroupId = 0, supplierId = 0;
            long prodGroupId = 0, imeiProdId = 0, qtyProdId = 0;
            long custGroupId = 0, customerId = 0;
            long areaId = 0, wh1Id = 0, wh2Id = 0, loc1Id = 0, loc2Id = 0;
            long installerId = 0, orderInternalId = 0, orderPartnerId = 0;

            // =========================================================================
            // 1. KHỞI TẠO DATABASE, SCHEMA & AUDIT TRIGGERS
            // =========================================================================
            Step("1. Hệ thống & Schema", "Khởi tạo Database từ schema.sql & seed_empty.sql + Gắn Audit Triggers", () =>
            {
                db.Initialize();
                v7Orders.Initialize();
                catalog.Initialize();
                productMaster.Initialize();
                auth.Initialize();
                audit.Initialize();

                using var c = new SqliteConnection($"Data Source={dbPath};Foreign Keys=True");
                c.Open();
                using var fk = c.CreateCommand();
                fk.CommandText = "PRAGMA foreign_key_check;";
                using var r = fk.ExecuteReader();
                Assert(!r.Read(), "Phát hiện lỗi khóa ngoại ngay sau khi khởi tạo.");

                using var trig = c.CreateCommand();
                trig.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='trigger' AND name LIKE 'tnm_audit_%'";
                var trigCount = Convert.ToInt64(trig.ExecuteScalar());
                Assert(trigCount >= 60, $"Số lượng trigger audit quá ít ({trigCount}).");
                return $"Khởi tạo sạch hoàn tất · {trigCount} SQLite Audit Triggers đang hoạt động.";
            });

            // =========================================================================
            // 2. XÁC THỰC, OWNER PROTECTION, RBAC & PHẠM VI KHO
            // =========================================================================
            Step("2. Bảo mật & Phân quyền", "Xác thực Owner mặc định, bắt buộc đổi mật khẩu & Đổi mật khẩu thành công", () =>
            {
                var acc = auth.Authenticate("owner", AuthRepository.DefaultOwnerPassword);
                Assert(acc is not null, "Không đăng nhập được bằng tài khoản owner mặc định.");
                ownerId = acc!.Id;
                Assert(auth.MustChangePassword(ownerId), "Tài khoản owner khởi tạo phải bật cờ bắt buộc đổi mật khẩu.");
                Assert(auth.AllowedPermissions(ownerId).Count == 0, "Khi chưa đổi mật khẩu khởi tạo, không được cấp quyền nghiệp vụ.");

                auth.ChangeOwnPassword(ownerId, AuthRepository.DefaultOwnerPassword, "NewOwnerPass2026");
                Assert(!auth.MustChangePassword(ownerId), "Sau khi đổi mật khẩu, cờ must_change_password phải tắt.");
                Assert(auth.AllowedPermissions(ownerId).Count > 50, "Owner sau khi đổi mật khẩu phải có toàn bộ quyền đã triển khai.");
                return $"Owner #{ownerId} xác thực & đổi mật khẩu chuẩn xác ({auth.AllowedPermissions(ownerId).Count} quyền).";
            });

            Step("2. Bảo mật & Phân quyền", "Kiểm tra Trigger bảo vệ Owner, Tạo User, Override quyền & Giới hạn kho", () =>
            {
                var roles = auth.AllRoles();
                var whRoleId = roles.First(r => r.Code == "WAREHOUSE").Id;
                auth.CreateUser(ownerId, "nv_kho_test", "Nhân viên Kho Test", "KhoPassword2026", [whRoleId],
                    new Dictionary<string, string> { [Permissions.ProductsCreate] = "ALLOW", [Permissions.InventoryReceive] = "DENY" });

                var created = auth.AllUsers().First(u => u.Username == "nv_kho_test");
                staffUserId = created.Id;
                var rights = auth.AllowedPermissions(staffUserId);
                Assert(rights.Contains(Permissions.ProductsCreate), "Quyền ALLOW riêng (products.create) chưa có hiệu lực.");
                Assert(!rights.Contains(Permissions.InventoryReceive), "Quyền DENY riêng (inventory.receive) chưa chặn được quyền Role.");

                // Kiểm tra role ACCOUNTANT có đủ 4 quyền xem phân mục công nợ
                var accRoleId = roles.First(r => r.Code == "ACCOUNTANT").Id;
                auth.CreateUser(ownerId, "ke_toan_test", "Kế toán Test", "KeToanPass2026", [accRoleId], new Dictionary<string, string>());
                var accUserId = auth.AllUsers().First(u => u.Username == "ke_toan_test").Id;
                var accRights = auth.AllowedPermissions(accUserId);
                Assert(accRights.Contains(Permissions.FinanceCustomerView) &&
                       accRights.Contains(Permissions.FinanceSupplierView) &&
                       accRights.Contains(Permissions.FinanceRenewView) &&
                       accRights.Contains(Permissions.FinanceOtherView),
                    "Vai trò ACCOUNTANT phải có đầy đủ 4 quyền xem phân mục công nợ.");

                // Kiểm tra khóa cứng quyền xem Lịch sử / Lưu vết / Log: chỉ Main, Owner, Admin được xem và không thể tùy chỉnh
                Assert(auth.CanViewSystemLogs(ownerId), "Tài khoản Owner phải có quyền xem Log hệ thống.");
                Assert(auth.CanViewRowLogs(ownerId), "Tài khoản Owner phải có quyền xem Log từng dòng trên bảng.");
                var adminRoleId = roles.First(r => r.Code == "ADMIN").Id;
                auth.CreateUser(ownerId, "admin_test", "Quản trị viên Test", "AdminPass2026", [adminRoleId]);
                var adminUserId = auth.AllUsers().First(u => u.Username == "admin_test").Id;
                Assert(auth.CanViewSystemLogs(adminUserId), "Vai trò ADMIN phải có quyền xem Log chung tổng.");
                Assert(!auth.CanViewRowLogs(adminUserId), "Vai trò ADMIN không được phép xem Log từng dòng trên bảng (chỉ Main & Owner).");
                Assert(!auth.CanViewSystemLogs(staffUserId) && !auth.CanViewSystemLogs(accUserId),
                    "Vai trò WAREHOUSE và ACCOUNTANT không được phép xem Log / Lịch sử / Lưu vết.");
                Assert(!accRights.Contains(Permissions.ReportsAuditView) && !accRights.Contains(Permissions.InventoryLedgerView) && !accRights.Contains(Permissions.DevicesRenewalsView),
                    "Vai trò ACCOUNTANT không được kế thừa các quyền Lịch sử / Lưu vết cố định.");
                AssertThrows(() => auth.SaveUserPermissions(ownerId, accUserId, new Dictionary<string, string> { [Permissions.ReportsAuditView] = "ALLOW" }),
                    "Chặn tùy chỉnh cấp riêng quyền xem Log cho cá nhân ngoài Main/Owner/Admin");
                AssertThrows(() => auth.SaveRolePermissions(ownerId, accRoleId, [Permissions.FinanceView, Permissions.ReportsAuditView]),
                    "Chặn tùy chỉnh gán quyền xem Log vào vai trò mẫu ngoài Admin");

                // Kiểm tra chống khóa/sửa Owner
                AssertThrows(() => auth.UpdateUser(staffUserId, ownerId, "Hack", false, "", [whRoleId]), "Chặn sửa tài khoản Owner");
                return $"Tạo User #{staffUserId}, Kế toán #{accUserId} & Admin #{adminUserId} · Khóa cứng quyền Xem Log (Main/Owner/Admin) & Bảo vệ Owner hoạt động đúng.";
            });

            // =========================================================================
            // 3. DANH MỤC ĐẦU VÀO V7, CẤP SKU TỰ ĐỘNG & ĐỊNH GIÁ NHÓM
            // =========================================================================
            Step("3. Danh mục & Định giá V7", "Tạo Nhóm NCC, NCC, Nhóm SP, Khu vực, Kho, Nhóm KH & Khách hàng", () =>
            {
                supGroupId = catalog.SaveGroup(ownerId, "SUPPLIER", null, "NCC_DIENTU", "Nhóm NCC Điện tử");
                supplierId = catalog.SaveSupplier(ownerId, null, "NCC001", "Công ty Thiết bị Định vị Á Châu", supGroupId, "0909111222", "0301234567", "123 Nguyễn Văn Linh, Q7, TP.HCM", "Vietcombank", "CONG TY TNHH DINH VI A CHAU", "0071009998888");
                var supCheck = catalog.Suppliers().First(s => s.Id == supplierId);
                Assert(supCheck.Address.Contains("Nguyễn Văn Linh") && supCheck.BankName == "Vietcombank" && supCheck.BankAccountHolder == "CONG TY TNHH DINH VI A CHAU" && supCheck.BankAccountNumber == "0071009998888",
                    "Lưu và đọc thông tin Địa chỉ & Ngân hàng Nhà cung cấp không khớp.");

                prodGroupId = catalog.SaveGroup(ownerId, "PRODUCT", null, "GPS_CAM", "Thiết bị Giám sát Hành trình");
                custGroupId = catalog.SaveGroup(ownerId, "CUSTOMER", null, "HTX_VIP", "Hợp tác xã Vận tải VIP");
                Assert(catalog.PeekNextCustomerCode() == "KH00010", "Mã KH dự kiến bắt đầu phải là KH00010.");
                customerId = catalog.SaveCustomer(ownerId, null, "", "HTX Vận tải Sài Gòn Xanh", custGroupId, "0908888999", "Quận 7, TP.HCM", "Sale Nguyễn Minh Anh");
                var customer2Id = catalog.SaveCustomer(ownerId, null, "", "Công ty Vận tải Miền Tây", custGroupId, "0907777888", "Cần Thơ", "Đại lý Miền Tây");
                var custs = catalog.Customers();
                var c1 = custs.First(c => c.Id == customerId);
                var c2 = custs.First(c => c.Id == customer2Id);
                Assert(c1.Code == "KH00010" && c2.Code == "KH00011", $"Mã KH tự động nhảy không đúng thứ tự: {c1.Code}, {c2.Code}");
                Assert(catalog.PeekNextCustomerCode() == "KH00012", $"Mã KH tiếp theo phải là KH00012 (thực tế: {catalog.PeekNextCustomerCode()}).");

                areaId = catalog.SaveGroup(ownerId, "AREA", null, "KV_HCM", "Khu vực TP.HCM");
                wh1Id = catalog.SaveWarehouse(ownerId, null, "KHO_Q7", "Kho Trung tâm Quận 7", areaId, "Nguyễn Văn Linh, Q7");
                wh2Id = catalog.SaveWarehouse(ownerId, null, "KHO_TD", "Kho Thủ Đức", areaId, "Xa lộ Hà Nội, Thủ Đức");

                var locs = ops.Locations(ownerId);
                loc1Id = locs.First(l => l.WarehouseId == wh1Id && l.Code == "MAIN").Id;
                loc2Id = locs.First(l => l.WarehouseId == wh2Id && l.Code == "MAIN").Id;

                installerId = catalog.SaveInstaller(ownerId, null, "KT001", "Nguyễn Kỹ Thuật", "0912333444", "Cộng tác viên lắp đặt");
                Assert(db.Suppliers().Count >= 1 && db.Technicians().Count >= 1, "Danh sách NCC và Nhân sự kỹ thuật trên DemoDb phải truy vấn hợp lệ.");
                return $"Đã tạo NCC #{supplierId}, KH #{customerId}, Nhân sự lắp #{installerId}, Kho #{wh1Id} & #{wh2Id} (tự sinh vị trí MAIN).";
            });

            Step("3. Danh mục & Định giá V7", "Tạo Sản phẩm chuẩn V7 (Tự sinh mã DX00001, DX00002) & Cập nhật mã SKU", () =>
            {
                var sku1 = productMaster.Save(ownerId, new ProductMaster.ProductDraft(null, prodGroupId, "Thiết bị GPS 4G Hợp chuẩn", "GOODS", "Bộ", true, 12));
                var sku2 = productMaster.Save(ownerId, new ProductMaster.ProductDraft(null, prodGroupId, "Thẻ nhớ Camera 64GB Công nghiệp", "GOODS", "Cái", false, 24));
                Assert(sku1 == "DX00001" && sku2 == "DX00002", $"Mã SKU tự động không đúng thứ tự: {sku1}, {sku2}");

                var allProds = productMaster.Products();
                imeiProdId = allProds.First(p => p.Sku == "DX00001").Id;
                qtyProdId = allProds.First(p => p.Sku == "DX00002").Id;

                return $"Tạo thành công {sku1} (IMEI, ID #{imeiProdId}) & {sku2} (Số lượng, ID #{qtyProdId}).";
            });

            Step("3. Danh mục & Định giá V7", "Thiết lập Bảng giá Nhập (Nhóm NCC), Giá Bán & Chiến dịch Ưu đãi (Nhóm KH)", () =>
            {
                catalog.SetSupplierGroupPrice(ownerId, supGroupId, imeiProdId, 900_000, DateTime.Today);
                catalog.SetSupplierGroupPrice(ownerId, supGroupId, qtyProdId, 150_000, DateTime.Today);

                catalog.SetCustomerGroupPrice(ownerId, custGroupId, imeiProdId, 1_500_000, 1_800_000, 500_000, DateTime.Today);
                catalog.SetCustomerGroupPrice(ownerId, custGroupId, qtyProdId, 200_000, 200_000, 0, DateTime.Today);
                catalog.SaveCampaign(ownerId, null, custGroupId, "Ưu đãi HTX 10%", 10, DateTime.Today.AddDays(-1), DateTime.Today.AddDays(15));
                catalog.SetInstallerRate(ownerId, installerId, imeiProdId, 135_000, DateTime.Today);
                catalog.SetInstallerRate(ownerId, installerId, qtyProdId, 30_000, DateTime.Today);

                var buyQuote = catalog.QuotePurchase(supplierId, qtyProdId);
                Assert(buyQuote == 150_000, $"Giá nhập báo sai: {buyQuote}");

                var saleQuote = catalog.QuoteSale(customerId, imeiProdId, "INSTALLED");
                Assert(saleQuote.BasePrice == 1_800_000 && saleQuote.DiscountPercent == 10 && saleQuote.FinalPrice == 1_620_000,
                    $"Giá bán sau chiết khấu không đúng: Base={saleQuote.BasePrice}, Final={saleQuote.FinalPrice}");

                var installerQuote = catalog.QuoteInstallerRate(installerId, imeiProdId);
                Assert(installerQuote == 135_000, $"Đơn giá đi lắp theo SP báo sai: {installerQuote}");

                return $"Tra giá tự động chuẩn xác: Giá nhập = {buyQuote:N0} ₫ · Giá bán sau KM = {saleQuote.FinalPrice:N0} ₫ · Đơn giá đi lắp SP = {installerQuote:N0} ₫.";
            });

            // =========================================================================
            // 4. KHO SỐ LƯỢNG, ĐIỀU CHUYỂN LIÊN KHO & KIỂM KÊ TỒN KHO
            // =========================================================================
            Step("4. Kho Số lượng", "Nhập kho số lượng trực tiếp (chọn NCC & đơn giá lô) -> Kiểm tra tăng tồn & Công nợ NCC", () =>
            {
                var quoted = db.QuoteSupplierProductCost(supplierId, qtyProdId);
                Assert(quoted.UnitCostVnd == 150_000, $"QuoteSupplierProductCost phải trả về 150.000 ₫ (thực tế: {quoted.UnitCostVnd})");
                ops.MoveQuantity(ownerId, qtyProdId, wh1Id, loc1Id, 50, incoming: true, "Nhập lô thẻ nhớ đợt 1", supplierId, 150_000);
                var bal = ops.Balances(ownerId).First(b => b.ProductId == qtyProdId && b.WarehouseId == wh1Id).Quantity;
                Assert(bal == 50, $"Tồn kho sau khi nhập kho số lượng phải bằng 50, thực tế = {bal}");
                Assert(db.Invoices().Any(i => i.Type == "PURCHASE" && i.Total == 7_500_000),
                    "Sau khi nhập kho số lượng phải tự động sinh hóa đơn Công nợ Nhà cung cấp (PURCHASE) 7.500.000 ₫.");
                return $"Đã nhập kho số lượng gắn NCC #{supplierId} · Tồn kho DX00002 = {bal} · Tự động sinh công nợ NCC 7.500.000 ₫.";
            });

            Step("4. Kho Số lượng", "Xuất kho, Điều chuyển liên kho & Chặn xuất âm tồn", () =>
            {
                ops.MoveQuantity(ownerId, qtyProdId, wh1Id, loc1Id, 10, incoming: false, "Xuất 10 thẻ nhớ lẻ");
                ops.TransferQuantity(ownerId, qtyProdId, wh1Id, loc1Id, wh2Id, loc2Id, 15, "Chuyển 15 cái sang Kho Thủ Đức");

                var bal1 = ops.Balances(ownerId).First(b => b.ProductId == qtyProdId && b.WarehouseId == wh1Id).Quantity;
                var bal2 = ops.Balances(ownerId).First(b => b.ProductId == qtyProdId && b.WarehouseId == wh2Id).Quantity;
                Assert(bal1 == 25 && bal2 == 15, $"Tồn sau điều chuyển sai: Kho 1={bal1}, Kho 2={bal2}");

                AssertThrows(() => ops.MoveQuantity(ownerId, qtyProdId, wh2Id, loc2Id, 999, incoming: false, "Xuất quá tồn"), "Chặn âm tồn kho số lượng");
                return $"Sau xuất & điều chuyển: Kho Q7 còn {bal1}, Kho Thủ Đức có {bal2} · Chặn xuất vượt tồn thành công.";
            });

            Step("4. Kho Số lượng", "Kiểm kê Số lượng (DRAFT -> Đếm -> Duyệt điều chỉnh ADJUST 1 lần)", () =>
            {
                var countId = ops.StartCount(ownerId, wh1Id, loc1Id, "Kiểm kê định kỳ Q7");
                ops.SetCountLine(ownerId, countId, qtyProdId, 23); // Hao hụt 2 cái so với tồn sổ 25
                ops.ApproveCount(ownerId, countId);

                var balAfter = ops.Balances(ownerId).First(b => b.ProductId == qtyProdId && b.WarehouseId == wh1Id).Quantity;
                Assert(balAfter == 23, $"Tồn kho sau duyệt kiểm kê phải là 23, thực tế = {balAfter}");

                AssertThrows(() => ops.ApproveCount(ownerId, countId), "Chặn duyệt lại phiên kiểm kê đã APPROVED");
                return $"Phiên kiểm kê #{countId} đã duyệt bút toán ADJUST (-2) · Tồn mới = {balAfter}.";
            });

            // =========================================================================
            // 5. KHO THIẾT BỊ IMEI & BẢO HÀNH RMA
            // =========================================================================
            Step("5. Kho IMEI & Bảo hành", "Nhập lô IMEI, Luân chuyển Ký gửi / Kỹ thuật & Thu hồi về kho", () =>
            {
                db.ActorId = ownerId;
                var count = db.Receive(imeiProdId, wh1Id, "860000000000001\n860000000000002\n860000000000003");
                Assert(count == 3, "Số lượng IMEI nhập phải bằng 3.");

                var units = db.Stock();
                var u2 = units.First(u => u.Imei == "860000000000002").Id;
                var u3 = units.First(u => u.Imei == "860000000000003").Id;
                var techId = db.Technicians().First().Id;

                // Ký gửi khách hàng rồi thu hồi
                db.MoveStock(u2, "CONSIGN_OUT", customerId);
                Assert(db.Stock().First(u => u.Id == u2).Status == "CONSIGNED", "Trạng thái sau CONSIGN_OUT phải là CONSIGNED.");
                db.MoveStock(u2, "CONSIGN_RETURN", wh1Id);
                Assert(db.Stock().First(u => u.Id == u2).Status == "IN_STOCK", "Trạng thái sau CONSIGN_RETURN phải là IN_STOCK.");

                // Xuất kỹ thuật rồi thu hồi
                db.MoveStock(u3, "TECH_OUT", techId);
                Assert(db.Stock().First(u => u.Id == u3).Status == "TECHNICIAN", "Trạng thái sau TECH_OUT phải là TECHNICIAN.");
                db.MoveStock(u3, "TECH_RETURN", wh1Id);
                Assert(db.Stock().First(u => u.Id == u3).Status == "IN_STOCK", "Trạng thái sau TECH_RETURN phải là IN_STOCK.");

                return "Đã nhập 3 IMEI và kiểm tra trọn vẹn chu trình Ký gửi ↔ Kho, Kỹ thuật ↔ Kho.";
            });

            Step("5. Kho IMEI & Bảo hành", "Quy trình Bảo hành RMA: Tiếp nhận -> Gửi NCC -> Hoàn tất trả kho", () =>
            {
                var u3 = db.Stock().First(u => u.Imei == "860000000000003").Id;
                var caseId = ops.OpenWarranty(ownerId, u3, "Lỗi mất tín hiệu anten GPS", "Khách báo kiểm tra");
                Assert(db.Stock().First(u => u.Id == u3).Status == "WARRANTY", "Thiết bị mở bảo hành phải ở trạng thái WARRANTY.");

                ops.SetWarrantyStatus(ownerId, caseId, "SENT_SUPPLIER", wh1Id, supplierId, "Đã gửi hãng bảo hành");
                Assert(db.Stock().First(u => u.Id == u3).Status == "SUPPLIER", "Thiết bị gửi hãng phải ở trạng thái SUPPLIER.");

                ops.SetWarrantyStatus(ownerId, caseId, "COMPLETED", wh1Id, null, "Hãng đã đổi bo mạch, trả về kho Q7");
                Assert(db.Stock().First(u => u.Id == u3).Status == "IN_STOCK", "Thiết bị hoàn tất bảo hành phải về lại IN_STOCK.");

                return $"Ca bảo hành #{caseId} cho IMEI 860000000000003 đã hoàn tất (RECEIVED -> SENT_SUPPLIER -> COMPLETED).";
            });

            // =========================================================================
            // 6. ĐƠN HÀNG & ĐIỀU PHỐI LẮP ĐẶT V7 (INTERNAL & PARTNER)
            // =========================================================================
            Step("6. Đơn hàng & Điều phối V7", "Luồng SO Nhiều sản phẩm (INTERNAL): Tạo đơn 2 SP (2 GPS + 1 Thẻ nhớ) -> Duyệt -> Điều phối -> Báo 2 IMEI -> Hoàn tất", () =>
            {
                orderInternalId = v7Orders.CreateMulti(ownerId, customerId,
                    [new V7OrderLineDraft(imeiProdId, 2), new V7OrderLineDraft(qtyProdId, 1)],
                    "Bến xe Quận 8, TP.HCM", "Lắp 2 xe tải + 1 thẻ nhớ", cod: true,
                    customerPhone: "0908888999", installAt: "01/11/2026 09:30:00", saleSource: "Sale Nguyễn Minh Anh");
                v7Orders.Approve(ownerId, orderInternalId, wh1Id);
                v7Orders.Dispatch(ownerId, orderInternalId, partner: false, "Nguyễn Kỹ Thuật", installerEmployeeId: installerId);
                v7Orders.Report(ownerId, orderInternalId, "860000000000001, 860000000000002", "51C-888.99, 51C-999.00", "VIN88899, VIN99900");
                v7Orders.Complete(ownerId, orderInternalId);

                var orderRow = v7Orders.List().First(o => o.Id == orderInternalId);
                // Giá sau KM 10%: 2 * 1,620,000 + 1 * 180,000 = 3,420,000
                // Công lắp: 2 * 135,000 + 1 * 30,000 = 300,000
                Assert(orderRow.Status == "COMPLETED" && orderRow.Price == 3_420_000 && orderRow.Lines.Count == 3,
                    $"Đơn nhiều SP sai trạng thái, giá hoặc số dòng: {orderRow.Status}, Price={orderRow.Price}, Lines={orderRow.Lines.Count}");
                Assert(orderRow.CustomerPhone == "0908888999" && orderRow.SaleSource.Contains("Nguyễn Minh Anh") && orderRow.InstallAt == "01/11/2026 09:30:00",
                    "Thiếu thông tin SĐT KH, Nguồn Sale hoặc Thời gian lắp trên đơn hàng.");
                Assert(orderRow.InstallerEmployeeId == installerId && orderRow.InstallerFee == 300_000,
                    $"Tổng công lắp đặt của nhân sự trên đơn nhiều SP không đúng: {orderRow.InstallerFee}");
                Assert(db.Stock().First(u => u.Imei == "860000000000001").Status == "INSTALLED" &&
                       db.Stock().First(u => u.Imei == "860000000000002").Status == "INSTALLED",
                    "Cả 2 IMEI nội bộ sau khi hoàn tất đơn phải chuyển sang INSTALLED.");
                Assert(db.Devices().Any(d => d.Imei == "860000000000001" && d.Plate == "51C-888.99") &&
                       db.Devices().Any(d => d.Imei == "860000000000002" && d.Plate == "51C-999.00"),
                    "Phải tự động sinh 2 thuê bao trong bảng activations.");
                var qtyAfter = ops.Balances(ownerId).First(b => b.ProductId == qtyProdId && b.WarehouseId == wh1Id).Quantity;
                Assert(qtyAfter == 22, $"Tồn số lượng DX00002 phải tự động trừ 1 (23 -> 22), thực tế = {qtyAfter}");
                Assert(db.Invoices().Any(i => i.Type == "SALE" && i.Total == 3_420_000), "Phải tự động sinh hóa đơn phải thu SALE tổng 3.420.000 ₫.");
                Assert(db.Invoices().Any(i => i.Type == "SERVICE" && i.Total == 300_000), "Phải tự động sinh công nợ chi phí công lắp kỹ thuật (SERVICE) 300.000 ₫.");

                return $"Đơn {orderRow.Code} (3 dòng SP) hoàn tất · Trừ 2 IMEI & 1 Thẻ nhớ · Tự sinh HĐ Khách {orderRow.Price:N0} ₫ & Công nợ Kỹ thuật {orderRow.InstallerFee:N0} ₫.";
            });

            Step("6. Đơn hàng & Điều phối V7", "Luồng SO Đối tác (PARTNER): Không trừ kho nội bộ nhưng vẫn kích hoạt thuê bao & công nợ", () =>
            {
                // Kiểm tra bắt buộc nhập tên Hãng khi chọn nguồn Nhà cung cấp / Hãng lắp đặt
                AssertThrows(() => v7Orders.CreateMulti(ownerId, customerId, [new V7OrderLineDraft(imeiProdId, 1)],
                    "55 đường 30/4", "Test", false, "0886287429", "15g00 thứ 3 ( 20/10/2026)", "Seller",
                    contactName: "Lâm Hằng ( xe Đỗ Văn Hội)", durationMonths: 12, warehouseId: wh1Id,
                    partner: true, installer: "", deductStock: false),
                    "Chặn nguồn Hãng lắp đặt khi bỏ trống tên Hãng");

                var stockBefore = db.Stock().Count(s => s.Status == "IN_STOCK");
                var summaryBefore = db.ProductStockSummaries().First(s => s.ProductId == imeiProdId).InStockQty;
                orderPartnerId = v7Orders.CreateMulti(ownerId, customerId, [new V7OrderLineDraft(imeiProdId, 1)],
                    "55 đường 30/4", "không thu tiền, khi đến địa chỉ lắp liên hệ sdt: 0886287429", cod: false,
                    customerPhone: "0886287429", installAt: "15g00 thứ 3 ( 20/10/2026)", saleSource: "HTX Nam Hi",
                    contactName: "Lâm Hằng ( xe Đỗ Văn Hội)", durationMonths: 12, warehouseId: wh1Id,
                    partner: true, installer: "Hãng lắp đặt Á Châu", deductStock: false);
                v7Orders.Report(ownerId, orderPartnerId, "869999999999999", "61C-123.45", "xe Đỗ Văn Hội");
                v7Orders.Complete(ownerId, orderPartnerId, activatedDate: "2026-10-20");

                var stockAfter = db.Stock().Count(s => s.Status == "IN_STOCK");
                var summaryAfter = db.ProductStockSummaries().First(s => s.ProductId == imeiProdId).InStockQty;
                Assert(stockBefore == stockAfter && summaryBefore == summaryAfter, "Đơn PARTNER (Không trừ tồn kho) không được trừ tồn kho nội bộ.");
                var devPartner = db.Devices().FirstOrDefault(d => d.Imei == "869999999999999");
                Assert(devPartner is not null && devPartner.ActivatedAt == "2026-10-20" && devPartner.ExpiresAt == "2027-10-20",
                    $"Đơn PARTNER phải kích hoạt đúng Ngày kích hoạt 2026-10-20 -> 2027-10-20 (thực tế: {devPartner?.ActivatedAt} -> {devPartner?.ExpiresAt}).");
                var allOrdersBeforePriceChange = v7Orders.List();
                var completedInternalBefore = allOrdersBeforePriceChange.First(o => o.Id == orderInternalId);
                Assert(completedInternalBefore.IsImmutable && completedInternalBefore.Price == 3_420_000,
                    "Đơn hoàn thành phải bật cờ IsImmutable và giữ đúng giá Snapshot 3.420.000 ₫.");

                // Kiểm tra khóa bất biến đơn hàng đã hoàn thành (COMPLETED_ORDER_IMMUTABLE) ở cả tầng C# và SQLite Trigger
                AssertThrows(() => v7Orders.UpdateOrderInfo(ownerId, orderInternalId, "Sửa trái phép", "0900000000", "Địa chỉ mới", "02/11/2026", 24, "Hack", false, wh1Id, false, "Kỹ thuật khác", installerId, true),
                    "Chặn cập nhật đơn hàng đã COMPLETED");
                AssertThrows(() => v7Orders.Cancel(ownerId, orderInternalId),
                    "Chặn hủy đơn hàng đã COMPLETED");
                AssertThrows(() =>
                {
                    using var c = new SqliteConnection($"Data Source={dbPath};Foreign Keys=True");
                    c.Open();
                    using var cmd = c.CreateCommand();
                    cmd.CommandText = "UPDATE v7_orders SET price_vnd = 9999999 WHERE id = $id";
                    cmd.Parameters.AddWithValue("$id", orderInternalId);
                    cmd.ExecuteNonQuery();
                }, "SQLite Trigger trg_v7_orders_lock_completed_update");

                // Thay đổi giá sản phẩm theo thị trường trong tương lai -> Đơn hoàn thành vẫn giữ nguyên giá cố định Snapshot
                catalog.SetSupplierGroupPrice(ownerId, supGroupId, imeiProdId, 1_350_000, DateTime.Today);
                catalog.SetCustomerGroupPrice(ownerId, custGroupId, imeiProdId, 2_400_000, 2_600_000, 800_000, DateTime.Today);

                var completedInternalAfter = v7Orders.List().First(o => o.Id == orderInternalId);
                Assert(completedInternalAfter.Price == 3_420_000 && completedInternalAfter.CostSnapshot == completedInternalBefore.CostSnapshot && completedInternalAfter.GrossProfitSnapshot == completedInternalBefore.GrossProfitSnapshot,
                    $"Khi giá sản phẩm thay đổi trong tương lai, đơn hoàn thành phải giữ nguyên giá cố định Snapshot (Price={completedInternalAfter.Price}, Cost={completedInternalAfter.CostSnapshot}).");

                return $"Đơn SO7-{orderPartnerId:000000} hoàn tất · Khóa bất biến đơn COMPLETED & Bảo toàn Giá cố định Snapshot khi giá SP thị trường thay đổi.";
            });

            // =========================================================================
            // 7. QUẢN LÝ SELLER, GIA HẠN THIẾT BỊ CHỌN SELLER & THỐNG KÊ KẾ TOÁN CUỐI KỲ
            // =========================================================================
            Step("7. Gia hạn & Công nợ", "Quản lý Seller, Gia hạn thuê bao 12 tháng gắn Seller + Thống kê Kế toán Snapshot cuối kỳ", () =>
            {
                db.ActorId = ownerId;
                var newSellerId = catalog.SaveSeller(ownerId, null, "", "Seller Lê Hoàng Nam", "0918222333", "Phòng Kinh doanh B2B", 150_000, 90_000, "Chuyên HTX & Gia hạn");
                var sellerList = catalog.Sellers();
                var createdSeller = sellerList.First(s => s.Id == newSellerId);
                Assert(createdSeller.Code.StartsWith("SL"), $"Mã Seller tự sinh không hợp lệ: {createdSeller.Code}");

                var dev1 = db.Devices().First(d => d.Imei == "860000000000001");
                var oldExp = DateTime.Parse(dev1.ExpiresAt);

                // Gia hạn bằng CASH & chọn Seller Lê Hoàng Nam -> Hóa đơn RENEWAL lưu giá cố định Snapshot và ghi nhận Seller gia hạn
                db.Renew(dev1.ActivationId, "TNM", "CASH", createdSeller.Id, createdSeller.Name);
                var dev1After = db.Devices().First(d => d.ActivationId == dev1.ActivationId);
                var newExp = DateTime.Parse(dev1After.ExpiresAt);
                Assert(newExp.Year == oldExp.Year + 1, $"Hạn mới phải cộng thêm 1 năm: {dev1.ExpiresAt} -> {dev1After.ExpiresAt}");

                var latestRenewal = db.Renewals().First(r => r.Imei == "860000000000001");
                Assert(latestRenewal.SellerId == createdSeller.Id && latestRenewal.SellerName.Contains(createdSeller.Name),
                    $"Lịch sử gia hạn phải ghi nhận đúng Seller gia hạn: {latestRenewal.SellerName}");

                var renewInv = db.Invoices().First(i => i.Type == "RENEWAL");
                Assert(renewInv.Status == "PAID" && renewInv.Balance == 0 && renewInv.Total == latestRenewal.Price,
                    $"Hóa đơn gia hạn CASH phải PAID ngay với giá Snapshot {latestRenewal.Price:N0} ₫: Status={renewInv.Status}, Balance={renewInv.Balance}");

                var snapshots = db.CompletedOrderSnapshots();
                var sellerPeriodStats = db.SellerPeriodStats();
                Assert(snapshots.Count >= 2 && sellerPeriodStats.Any(s => s.SellerId == createdSeller.Id && s.RenewalCount >= 1 && s.TotalEstimatedCommissionVnd >= 90_000),
                    "Thống kê Kế toán cuối kỳ phải tổng hợp đầy đủ Đơn hàng hoàn thành Snapshot và Hoa hồng gia hạn theo Seller.");

                // Kiểm tra Admin cập nhật lịch sử gia hạn (UpdateRenewal), khóa số Kế toán (SetRenewalLock) & xóa lịch sử gia hạn (DeleteRenewal)
                var dev2 = db.Devices().First(d => d.Imei == "860000000000002");
                var dev2OrigExp = dev2.ExpiresAt;
                db.Renew(dev2.ActivationId, "HTX", "DEBT", createdSeller.Id, createdSeller.Name);
                var ren2 = db.Renewals().First(r => r.Imei == "860000000000002");
                Assert(db.SellerPeriodStats().First(s => s.SellerId == createdSeller.Id).RenewalCount == 2,
                    "Sau khi gia hạn thêm thiết bị thứ 2, số lượt gia hạn của Seller phải tăng lên 2.");

                // Cập nhật lại lịch sử gia hạn (thay đổi hạn mới + số tiền + phương thức thanh toán) khi chưa chốt số
                db.UpdateRenewal(ren2.Id, createdSeller.Id, createdSeller.Name, "B2C", ren2.StartDate, ren2.PreviousExpiry, "2029-12-31", 950_000, "CASH");
                Assert(db.Devices().First(d => d.ActivationId == dev2.ActivationId).ExpiresAt == "2029-12-31",
                    "Sau khi sửa lịch sử gia hạn, hạn hết hạn của thiết bị phải tự động cập nhật thành 2029-12-31.");
                var ren2Inv = db.Invoices().First(i => i.RenewalId == ren2.Id);
                Assert(ren2Inv.Total == 950_000 && ren2Inv.Status == "PAID",
                    $"Chứng từ Kế toán gia hạn phải tự động cập nhật theo số tiền mới 950.000 ₫ và trạng thái PAID (thực tế: {ren2Inv.Total}, {ren2Inv.Status}).");

                // Kế toán chốt số / khóa số -> chặn sửa / xóa lịch sử gia hạn kế toán đã khóa, nhưng vẫn cho phép cập nhật thông tin / hạn thiết bị (không làm lệch chứng từ đã khóa)
                db.SetRenewalLock(ren2.Id, true);
                AssertThrows(() => db.UpdateRenewal(ren2.Id, createdSeller.Id, createdSeller.Name, "TNM", ren2.StartDate, ren2.PreviousExpiry, "2030-01-01", 500_000, "DEBT"),
                    "Chặn cập nhật lịch sử gia hạn khi Kế toán đã chốt số");
                AssertThrows(() => db.DeleteRenewal(ren2.Id),
                    "Chặn xóa lịch sử gia hạn khi Kế toán đã chốt số");
                db.UpdateDeviceActivation(dev2.ActivationId, dev2.ActivatedAt, 12, dev2.Plate, dev2.VinNo, "2030-05-05", actorId: ownerId);
                Assert(db.Renewals().First(r => r.Id == ren2.Id).EndDate == "2029-12-31" && db.Invoices().First(i => i.RenewalId == ren2.Id).Total == 950_000,
                    "Cập nhật hạn trên Thiết bị không được làm thay đổi chứng từ gia hạn đã chốt sổ.");

                // Mở khóa và xóa lịch sử gia hạn -> khôi phục hạn thiết bị & xóa chứng từ kế toán + giảm hoa hồng Seller
                db.SetRenewalLock(ren2.Id, false);
                db.DeleteRenewal(ren2.Id);
                Assert(db.Devices().First(d => d.ActivationId == dev2.ActivationId).ExpiresAt == dev2OrigExp,
                    $"Sau khi xóa lịch sử gia hạn, hạn thiết bị phải khôi phục về {dev2OrigExp}.");
                Assert(!db.Invoices().Any(i => i.RenewalId == ren2.Id),
                    "Sau khi xóa lịch sử gia hạn, chứng từ kế toán của đợt gia hạn đó phải được xóa mềm.");
                Assert(db.SellerPeriodStats().First(s => s.SellerId == createdSeller.Id).RenewalCount == 1,
                    "Sau khi xóa lịch sử gia hạn, số lượt gia hạn và hoa hồng của Seller phải tự động giảm về 1.");

                // Kiểm tra nâng cấp Chuyển đổi HTX / Khách hàng trên Thiết bị (Cách 2 khi Gia hạn & Cách 1 tại Sửa thông tin):
                var retailGrpId = catalog.SaveGroup(ownerId, "CUSTOMER", null, "KH_LE_TEST", "Khách lẻ trực tiếp Test");
                catalog.SetCustomerGroupPrice(ownerId, retailGrpId, imeiProdId, 1_900_000, 2_100_000, 960_000, DateTime.Today);
                var retailCustId = catalog.SaveCustomer(ownerId, null, "", "Khách lẻ Trần Văn B", retailGrpId, "0933444555", "Q.Bình Thạnh", "Khách lẻ");
                var allTestUsers = auth.AllUsers();
                var testStaffId = allTestUsers.First(u => u.Username == "nv_kho_test").Id;
                var testAccId = allTestUsers.First(u => u.Username == "ke_toan_test").Id;
                var testAdminId = allTestUsers.First(u => u.Username == "admin_test").Id;

                Assert(db.CanTransferDeviceMethod1User(ownerId) && db.CanTransferDeviceMethod1User(testAdminId) && db.CanTransferDeviceMethod1User(testAccId) && !db.CanTransferDeviceMethod1User(testStaffId),
                    "Chuyển đơn vị (Cách 1) cho phép Owner/Admin/Quản lý/Kế toán/CSKH, chặn tài khoản chỉ có role Kho.");
                Assert(db.CanTransferDeviceOnRenewUser(ownerId) && db.CanTransferDeviceOnRenewUser(testAdminId) && db.CanTransferDeviceOnRenewUser(testAccId) && !db.CanTransferDeviceOnRenewUser(testStaffId),
                    "Chuyển đơn vị khi Gia hạn (Cách 2) cho phép Owner/Admin/Quản lý/Kế toán/CSKH, chặn tài khoản chỉ có role Kho.");

                // Cách 2: Nhân viên chỉ có role Kho bị chặn chuyển đơn vị khi gia hạn; Kế toán được phép chuyển dev1 từ HTX (800k) sang Khách lẻ (960k)
                AssertThrows(() => db.Renew(dev1.ActivationId, "B2C", "DEBT", createdSeller.Id, createdSeller.Name, targetCustomerId: retailCustId, actorId: testStaffId),
                    "Chặn tài khoản chỉ có role Kho chuyển HTX/Khách hàng khi bấm Gia hạn");
                db.Renew(dev1.ActivationId, "B2C", "DEBT", createdSeller.Id, createdSeller.Name, targetCustomerId: retailCustId, newPlateNo: "51H-999.88", actorId: testAccId);

                var dev1Transferred = db.Devices().First(d => d.ActivationId == dev1.ActivationId);
                Assert(dev1Transferred.CustomerId == retailCustId && dev1Transferred.RenewalPriceVnd == 960_000 && dev1Transferred.Plate == "51H-999.88",
                    $"Cách 2: Thiết bị phải chuyển sang Khách lẻ (960.000 ₫): Cust={dev1Transferred.CustomerId}, Price={dev1Transferred.RenewalPriceVnd}");
                var dev1Rens = db.Renewals().Where(r => r.Imei == "860000000000001").OrderBy(r => r.Id).ToList();
                Assert(dev1Rens.Count == 2 && dev1Rens[0].CustomerName.Contains("Sài Gòn Xanh") && dev1Rens[0].Price == 800_000 && dev1Rens[1].CustomerName.Contains("Trần Văn B") && dev1Rens[1].Price == 960_000,
                    $"Cách 2: Lịch sử & công nợ gia hạn cũ phải giữ nguyên ở HTX cũ (800k), chỉ đợt gia hạn mới ghi cho Khách mới (960k): [{dev1Rens[0].CustomerName}:{dev1Rens[0].Price}] vs [{dev1Rens[1].CustomerName}:{dev1Rens[1].Price}]");

                // Cách 1: Tài khoản chỉ có role Kho bị chặn chuyển đơn vị; Kế toán/Admin/CSKH/Owner được phép chuyển dev1 về lại HTX VIP -> cập nhật đồng bộ cả khâu sau về giá nhóm HTX (800k) & ghi log
                AssertThrows(() => db.UpdateDeviceActivation(dev1.ActivationId, dev1Transferred.ActivatedAt, 12, dev1Transferred.Plate, dev1Transferred.VinNo, dev1Transferred.ExpiresAt, createdSeller.Id, "ACTIVE", "Chủ xe HTX", "0909000111", customerId, testStaffId),
                    "Chặn tài khoản chỉ có role Kho thực hiện Cách 1 tại mục Sửa thông tin");

                var auditBeforeOwnerTransfer = db.Audits().Count(a => a.Action == "TRANSFER_DEVICE");
                var syncMsg = db.UpdateDeviceActivation(dev1.ActivationId, dev1Transferred.ActivatedAt, 12, dev1Transferred.Plate, dev1Transferred.VinNo, dev1Transferred.ExpiresAt, createdSeller.Id, "ACTIVE", "Chủ xe HTX", "0909000111", customerId, ownerId);
                var dev1BackToHtx = db.Devices().First(d => d.ActivationId == dev1.ActivationId);
                Assert(dev1BackToHtx.CustomerId == customerId && dev1BackToHtx.RenewalPriceVnd == 800_000,
                    $"Cách 1: Thiết bị phải quay về HTX VIP (800.000 ₫): {syncMsg}");
                var syncedRens = db.Renewals().Where(r => r.Imei == "860000000000001").ToList();
                Assert(syncedRens.All(r => r.CustomerName.Contains("Sài Gòn Xanh") && r.Price == 800_000),
                    "Cách 1: Toàn bộ đợt gia hạn chưa khóa sổ phải đồng bộ sang đơn vị mới và tính lại theo giá nhóm KH mới (800.000 ₫).");
                var syncedRenInvs = db.Invoices().Where(i => i.Type == "RENEWAL").ToList();
                Assert(syncedRenInvs.All(i => i.Customer.Contains("Sài Gòn Xanh") && i.Total == 800_000),
                    "Cách 1: Hóa đơn công nợ gia hạn tại /finance phải đổi tên sang đơn vị mới và cập nhật theo giá nhóm KH mới (800.000 ₫).");
                Assert(db.Audits().Count(a => a.Action == "TRANSFER_DEVICE") == auditBeforeOwnerTransfer + 1,
                    "Cách 1: Khi Owner thực hiện chuyển đơn vị phải ghi nhận đầy đủ vào Audit Log.");

                // Thanh toán 1 phần rồi thanh toán hết cho hóa đơn SALE
                var saleInv = db.Invoices().First(i => i.Type == "SALE" && i.Status == "OPEN" && i.Total == 3_420_000);
                db.PayInvoice(saleInv.Id, 1_420_000, "BANK");
                var saleInvPartial = db.Invoices().First(i => i.Id == saleInv.Id);
                Assert(saleInvPartial.Status == "PARTIAL" && saleInvPartial.Balance == 2_000_000, "Sau khi trả 1 phần, trạng thái phải là PARTIAL.");

                db.PayInvoice(saleInv.Id, 2_000_000, "CASH");
                var saleInvPaid = db.Invoices().First(i => i.Id == saleInv.Id);
                Assert(saleInvPaid.Status == "PAID" && saleInvPaid.Balance == 0, "Sau khi trả đủ, trạng thái phải là PAID.");

                // Kiểm tra chi trả công nợ Kỹ thuật (SERVICE) & lập + chi Hoa hồng Sale (COMMISSION)
                var srvInv = db.Invoices().First(i => i.Type == "SERVICE" && i.Total == 300_000);
                db.PayInvoice(srvInv.Id, 300_000, "BANK");
                Assert(db.Invoices().First(i => i.Id == srvInv.Id).Status == "PAID", "Công nợ kỹ thuật sau khi chi trả phải chuyển sang PAID.");

                var commId = db.CreateCustomInvoice("COMMISSION", null, null, "Sale Nguyễn Minh Anh", "Hoa hồng đơn SO7-000001", imeiProdId, 2, 100_000, DateTime.Today.AddDays(10).ToString("yyyy-MM-dd"));
                db.PayInvoice(commId, 200_000, "BANK");
                Assert(db.Invoices().First(i => i.Id == commId).Status == "PAID", "Công nợ hoa hồng Sale sau khi chi trả phải chuyển sang PAID.");

                // Kiểm tra chi trả công nợ Nhà cung cấp (Nhập hàng) vào Sổ quỹ & kiểm tra Sổ quỹ (Thu/Chi/Tồn: Tiền mặt & Ngân hàng)
                var purInv = db.Invoices().First(i => i.Type == "PURCHASE" && i.Balance > 0);
                db.PayInvoice(purInv.Id, 1_000_000, "CASH");
                var cb = db.CashBookSummary();
                var pDebts = db.PartnerDebtSummaries();
                Assert(cb.TotalInVnd > 0 && cb.TotalOutVnd >= 1_500_000 && cb.SupplierPaidVnd >= 1_000_000 && cb.TotalBalanceVnd == cb.TotalInVnd - cb.TotalOutVnd && cb.CashBalanceVnd == cb.CashInVnd - cb.CashOutVnd && cb.BankBalanceVnd == cb.BankInVnd - cb.BankOutVnd,
                    "Sổ quỹ phải tính đúng Khoản Thu, Khoản Chi (Nhập hàng NCC & Chi khác) và Tồn quỹ Tiền mặt / Ngân hàng.");
                Assert(pDebts.Any(d => d.CategoryCode == "SUPPLIER") && pDebts.Any(d => d.CategoryCode == "CUSTOMER") && pDebts.Any(d => d.CategoryCode == "SELLER"),
                    "Báo cáo Tổng hợp Công nợ phải bao gồm đủ 3 nhóm: Nhà cung cấp, Khách hàng và Sell.");
                Assert(db.Payments().Count >= 6, "Sổ phiếu thu/chi phải ghi nhận đầy đủ các giao dịch PT (IN) và PC (OUT).");

                // Kiểm tra luồng Quản lý Thu/Chi: tùy biến tạo Khoản Thu (IN) & Khoản Chi (OUT) rồi lập Phiếu Thu / Phiếu Chi chọn đúng khoản
                var customInCatId = db.SaveExpenseCategory(null, null, "Thu đặt cọc hợp đồng B2B", "1. Thu bán hàng & Lắp đặt", "CUSTOMER", "Thu tiền đặt cọc", 25, true, "IN");
                var customOutCatId = db.SaveExpenseCategory(null, null, "Chi phí vận chuyển chành xe", "2. Bán hàng & Lắp đặt", "FREE", "Chi gửi hàng chành xe", 25, true, "OUT");
                Assert(db.ExpenseCategories(false, "IN").Any(c => c.Id == customInCatId && c.IsIncome), "Khoản Thu vừa tạo phải xuất hiện trong danh sách chọn Khoản Thu (IN).");
                Assert(db.ExpenseCategories(false, "OUT").Any(c => c.Id == customOutCatId && !c.IsIncome), "Khoản Chi vừa tạo phải xuất hiện trong danh sách chọn Khoản Chi (OUT).");

                var ptVoucherId = db.SaveExpenseVoucher(null, customInCatId, "BANK", 500_000, null, "HTX Ánh Dương", null, customerId, null, null, null, null, "UNC-001", "Nhận đặt cọc lô 5 thiết bị", "IN");
                var pcVoucherId = db.SaveExpenseVoucher(null, customOutCatId, "CASH", 120_000, null, "Chành xe Phương Trang", null, null, null, null, null, null, "BILL-88", "Gửi hàng đi tỉnh", "OUT");
                var allVouchers = db.ExpenseVouchers();
                Assert(allVouchers.Any(v => v.Id == ptVoucherId && v.IsIncome && v.PaymentNo.StartsWith("PT-") && v.CategoryId == customInCatId), "Phiếu Thu lập từ Khoản Thu tùy biến phải mang mã PT- và gắn đúng CategoryId.");
                Assert(allVouchers.Any(v => v.Id == pcVoucherId && !v.IsIncome && v.PaymentNo.StartsWith("PC-") && v.CategoryId == customOutCatId), "Phiếu Chi lập từ Khoản Chi tùy biến phải mang mã PC- và gắn đúng CategoryId.");

                // Kiểm tra tính bất biến / chống trùng lặp (idempotent) của ReconcileAccountingData & tự động đồng bộ dữ liệu import khi ActorId = 0
                db.ActorId = 0;
                var (recPur, recSale, recRen, recSrv) = db.ReconcileAccountingData();
                Assert(recPur == 0 && recSale == 0 && recRen == 0 && recSrv == 0,
                    $"ReconcileAccountingData phải chống trùng lặp tuyệt đối khi dữ liệu đã có đủ chứng từ (thực tế: {recPur},{recSale},{recRen},{recSrv}).");

                using (var c = new SqliteConnection($"Data Source={dbPath};Foreign Keys=True"))
                {
                    c.Open();
                    AuditRuntime.Attach(c, () => 0);
                    using var cmd = c.CreateCommand();
                    cmd.CommandText = @"
                        INSERT INTO stock_units(product_id,imei,status,customer_id,supplier_id) VALUES($p,'868888888888888','INSTALLED',$c,$sup);
                        INSERT INTO activations(stock_unit_id,customer_id,product_id,plate_no,activated_at,expires_at)
                        VALUES(last_insert_rowid(),$c,$p,'51F-777.77','2026-11-01','2027-11-01');
                        INSERT INTO renewals(activation_id,source_type,renewed_at,previous_expiry,new_expiry,amount_vnd,payment_method)
                        VALUES(last_insert_rowid(),'B2C','2026-11-02','2027-11-01','2028-11-01',850000,'DEBT');";
                    cmd.Parameters.AddWithValue("$p", imeiProdId);
                    cmd.Parameters.AddWithValue("$c", customerId);
                    cmd.Parameters.AddWithValue("$sup", supplierId);
                    cmd.ExecuteNonQuery();
                }

                var (impPur, impSale, impRen, impSrv) = db.ReconcileAccountingData();
                Assert(impRen == 1,
                    $"ReconcileAccountingData khi ActorId=0 phải tự động sinh 1 RENEWAL cho đợt gia hạn chưa có chứng từ (thực tế: {impPur},{impSale},{impRen},{impSrv}).");
                var (impPur2, impSale2, impRen2, impSrv2) = db.ReconcileAccountingData();
                Assert(impPur2 == 0 && impSale2 == 0 && impRen2 == 0 && impSrv2 == 0,
                    "Gọi ReconcileAccountingData lần 2 phải trả về (0,0,0,0).");
                db.ActorId = ownerId;

                // Kiểm tra nâng cấp 2 Trụ cột (Thiết bị ↔ Đơn hàng 3 chế độ) + Giá tổng theo thời hạn & Đơn giá linh hoạt:
                // (A) Khai báo sẵn xe chưa có IMEI bên Thiết bị -> chưa tính vào Active
                var activeBeforePre = db.Dashboard().Active;
                db.CreateManualDeviceActivation(customerId, imeiProdId, "", "51K-111.22", "Chủ xe Khai báo trước", "0901222333",
                    DateTime.Today.ToString("yyyy-MM-dd"), DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), createdSeller.Id, "XANHGPS", "PENDING_INSTALL", "VIN-PRE-01");
                var preDev = db.Devices().First(d => d.Plate == "51K-111.22");
                Assert(preDev.IsPreDeclared && !preDev.HasInstallOrder && db.Dashboard().Active == activeBeforePre,
                    "Xe khai báo sẵn chờ lắp đặt phải có IsPreDeclared=true, chưa có đơn lắp và không đếm sớm vào Active.");

                // (B) 1/ Đơn lắp đặt gói 24 tháng liên kết xe khai báo sẵn -> tính đúng Giá có lắp 24T (12T + 1 năm GH 800k) & nâng cấp thẳng hồ sơ xe
                var price12M = v7Orders.PreviewUnitPrice(customerId, imeiProdId, includeInstallPrice: true, durationMonths: 12);
                var price24M = v7Orders.PreviewUnitPrice(customerId, imeiProdId, includeInstallPrice: true, durationMonths: 24);
                Assert(price24M == price12M + 800_000,
                    $"Giá lắp đặt gói 24 tháng phải bằng Giá lắp 12T ({price12M:N0}) + 1 năm gia hạn (800,000) = {price12M + 800_000:N0} (thực tế: {price24M:N0}).");

                var preInstallOrdId = v7Orders.CreateMulti(
                    ownerId, customerId,
                    [new V7OrderLineDraft(imeiProdId, 1, CustomUnitPrice: null, TargetActivationId: preDev.ActivationId, Imei: "860000000000003", PlateNo: "51K-111.22", VinNo: "VIN-PRE-01")],
                    "Bến xe Miền Đông", "Lắp xe đã khai báo sẵn gói 2 năm", false, "0901222333", null, createdSeller.Name, "Chủ xe Khai báo trước",
                    durationMonths: 24, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                    deductStock: true, sellerRecordId: createdSeller.Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: true);
                var preDevAfter = db.Devices().First(d => d.ActivationId == preDev.ActivationId);
                Assert(!preDevAfter.IsPreDeclared && preDevAfter.HasInstallOrder && preDevAfter.Imei == "860000000000003" && db.Devices().Count(d => d.Plate == "51K-111.22") == 1,
                    $"Sau khi hoàn thành Đơn lắp đặt SO7-{preInstallOrdId:000000}, xe khai báo sẵn phải chuyển sang ACTIVE gắn IMEI 860000000000003 mà không bị nhân đôi dòng.");

                // (C) 2/ Đơn bán thương mại (TM7-...) hoàn thành ngay 1 bước với Đơn giá chỉnh linh hoạt & 0 ₫ công lắp
                var commOrdId = v7Orders.CreateMulti(
                    ownerId, customerId,
                    [new V7OrderLineDraft(qtyProdId, 2, CustomUnitPrice: 165_000)],
                    "Giao sỉ tại văn phòng", "Đơn thương mại chỉnh giá linh hoạt", false, "0908888999", null, createdSeller.Name, "Đại diện HTX",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: null, installerEmployeeId: null,
                    deductStock: true, sellerRecordId: createdSeller.Id, noInstallFee: true, orderKind: "COMMERCIAL", completeImmediately: true);
                var commOrd = v7Orders.List().First(o => o.Id == commOrdId);
                Assert(commOrd.Code.StartsWith("TM7-") && commOrd.OrderKind == "COMMERCIAL" && commOrd.NoInstallFee && commOrd.InstallerFee == 0 && commOrd.Price == 330_000 && commOrd.Status == "COMPLETED",
                    $"Đơn bán thương mại phải mang mã TM7, công lắp = 0 ₫ và tổng giá = 330.000 ₫ (thực tế: {commOrd.Code}, Kind={commOrd.OrderKind}, Price={commOrd.Price}, Fee={commOrd.InstallerFee}).");

                // (D) 3/ Đơn gia hạn (GH7-...) gộp 2 xe gói ngắn hạn 3 tháng (tự tính 800k * 3/12 = 200k/xe -> tổng 400k) + Đánh mốc thời gian
                var quote3M = db.PreviewRenewalPriceForDuration(customerId, imeiProdId, 3);
                Assert(quote3M == 200_000, $"Giá gia hạn ngắn hạn 3 tháng của nhóm 800k/năm phải bằng 200.000 ₫ (thực tế: {quote3M:N0}).");
                var batchRenRes = v7Orders.CreateRenewalOrder(
                    ownerId,
                    targetCustomerId: null,
                    lines: [new V7RenewalLineDraft(dev1.ActivationId), new V7RenewalLineDraft(dev2.ActivationId)],
                    durationMonths: 3,
                    milestoneExpiryDate: null,
                    sourceType: "HTX",
                    paymentMethod: "DEBT",
                    sellerRecordId: createdSeller.Id,
                    saleSource: createdSeller.Name,
                    notes: "Gia hạn gộp 2 xe quý 1");
                Assert(batchRenRes.OrderCode.StartsWith("GH7-") && batchRenRes.RenewedCount == 2 && batchRenRes.TotalAmountVnd == 400_000,
                    $"Đơn gia hạn gộp 2 xe 3 tháng phải có mã GH7-... và tổng tiền 400.000 ₫ (thực tế: {batchRenRes.OrderCode}, Total={batchRenRes.TotalAmountVnd}).");
                Assert(db.Devices().First(d => d.ActivationId == dev1.ActivationId).LastRenewalOrderCode == batchRenRes.OrderCode,
                    "Bảng Thiết bị phải map chính xác mã Đơn gia hạn gần nhất (GH7-...).");

                var milestoneTarget = "2031-06-30";
                var msRenRes = v7Orders.CreateRenewalOrder(
                    ownerId,
                    targetCustomerId: null,
                    lines: [new V7RenewalLineDraft(preDev.ActivationId, CustomPriceVnd: 450_000)],
                    durationMonths: 12,
                    milestoneExpiryDate: milestoneTarget,
                    sourceType: "TNM",
                    paymentMethod: "CASH",
                    sellerRecordId: createdSeller.Id,
                    saleSource: createdSeller.Name);
                Assert(db.Devices().First(d => d.ActivationId == preDev.ActivationId).ExpiresAt == milestoneTarget && msRenRes.TotalAmountVnd == 450_000,
                    "Đơn gia hạn chế độ Đánh mốc thời gian + chỉnh đơn giá thực thu 450.000 ₫ phải ghi nhận đúng mốc 2031-06-30 cho thiết bị.");

                db.ActorId = 0;
                var (postPur, postSale, postRen, postSrv) = db.ReconcileAccountingData();
                Assert(postPur == 0 && postSale == 0 && postRen == 0 && postSrv == 0,
                    $"Sau khi lập Đơn lắp 24T + Đơn thương mại TM7 + Đơn gia hạn gộp GH7, ReconcileAccountingData không được sinh trùng hóa đơn (thực tế: {postPur},{postSale},{postRen},{postSrv}).");
                db.ActorId = ownerId;

                // (E) Kiểm tra luồng Hủy đơn / Xóa mềm đơn -> Hoàn trả IMEI về Kho + Tự giải phóng slot 'CHỜ-NHẬP-IMEI' + Cảnh báo trùng IMEI chuẩn xác:
                db.Receive(imeiProdId, wh1Id, "860000000000091\n860000000000092");
                // Đơn chờ nhập IMEI trừ kho trước 1 slot (sẽ mượn tạm 1 trong 2 IMEI trên)
                var anonOrdId = v7Orders.CreateMulti(ownerId, customerId, [new V7OrderLineDraft(imeiProdId, 1)],
                    "Kho Q7", "Đơn hoàn thành trước chờ bổ sung IMEI", false, "0908888999", null, createdSeller.Name, "KH Chờ IMEI",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                    deductStock: true, sellerRecordId: createdSeller.Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: true);
                Assert(v7Orders.List().First(o => o.Id == anonOrdId).HasMissingImei, "Đơn hoàn thành chưa nhập IMEI phải bật cờ HasMissingImei.");

                // Tạo đơn nháp báo IMEI 860000000000092 rồi HỦY ĐƠN -> IMEI phải được giải phóng sạch và nằm ở IN_STOCK
                var cancelOrdId = v7Orders.CreateMulti(ownerId, customerId, [new V7OrderLineDraft(imeiProdId, 1, Imei: "860000000000092", PlateNo: "51H-000.92")],
                    "Kho Q7", "Đơn test hủy trả kho", false, "0908888999", null, createdSeller.Name, "KH Hủy",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId, deductStock: true);
                // Trong lúc cancelOrdId chưa hủy, đơn khác nhập trùng 860000000000092 phải bị cảnh báo trùng rõ mã đơn
                AssertThrows(() => v7Orders.CreateMulti(ownerId, customerId, [new V7OrderLineDraft(imeiProdId, 1, Imei: "860000000000092")],
                    "Kho Q7", "Đơn trùng", false), "Cảnh báo trùng IMEI đang chờ xử lý ở đơn khác");

                v7Orders.Cancel(ownerId, cancelOrdId);
                var cancelledOrd = v7Orders.List().First(o => o.Id == cancelOrdId);
                Assert(cancelledOrd.Status == "CANCELLED" && string.IsNullOrEmpty(cancelledOrd.Imei) && cancelledOrd.Lines.All(l => string.IsNullOrEmpty(l.Imei)),
                    "Sau khi Hủy đơn, liên kết IMEI trên đơn hủy phải được gỡ sạch.");
                Assert(db.Stock().First(s => s.Imei == "860000000000092").Status == "IN_STOCK",
                    "Sau khi Hủy đơn, thiết bị 860000000000092 phải nằm ở trạng thái IN_STOCK trong Kho.");

                // Tạo & Hoàn thành đơn mới dùng 860000000000092 (tự động chuyển slot tạm nếu bị anonOrdId giữ chỗ, không báo trùng giả!)
                var specOrdId = v7Orders.CreateMulti(ownerId, customerId, [new V7OrderLineDraft(imeiProdId, 1, Imei: "860000000000092", PlateNo: "51H-111.92")],
                    "Kho Q7", "Đơn dùng lại IMEI từ đơn hủy", false, "0908888999", null, createdSeller.Name, "KH Lắp thật",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                    deductStock: true, sellerRecordId: createdSeller.Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: true);
                Assert(db.Devices().Any(d => d.Imei == "860000000000092" && !d.IsPreDeclared), "Đơn dùng lại IMEI từ đơn hủy phải hoàn thành và kích hoạt thành công.");

                // Xóa mềm đơn đã hoàn thành specOrdId -> hoàn trả 860000000000092 về lại IN_STOCK, sau đó xuất lại cho đơn mới thành công (không lỗi UNIQUE v7_stock_effects)
                v7Orders.SoftDeleteOrder(ownerId, specOrdId);
                Assert(db.Stock().First(s => s.Imei == "860000000000092").Status == "IN_STOCK" && !db.Devices().Any(d => d.Imei == "860000000000092"),
                    "Sau khi Xóa mềm đơn hoàn thành, thiết bị 860000000000092 phải quay về IN_STOCK tại Kho.");

                var reuseOrdId = v7Orders.CreateMulti(ownerId, customerId, [new V7OrderLineDraft(imeiProdId, 1, Imei: "860000000000092", PlateNo: "51H-222.92")],
                    "Kho Q7", "Đơn xuất lại IMEI sau xóa mềm", false, "0908888999", null, createdSeller.Name, "KH Xuất lại",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                    deductStock: true, sellerRecordId: createdSeller.Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: true);
                Assert(reuseOrdId > 0 && db.Devices().Any(d => d.Imei == "860000000000092" && d.Plate == "51H-222.92"),
                    "IMEI sau khi hoàn kho từ đơn xóa mềm phải xuất lại và kích hoạt ở đơn khác trơn tru.");
                var reuseOrdLoaded = v7Orders.List().First(o => o.Id == reuseOrdId);
                Assert(reuseOrdLoaded.CombinedImeiAndPlateDisplay == "860000000000092 · BS: 51H-222.92" && reuseOrdLoaded.ExportNotesDisplay.Contains("Đơn xuất lại IMEI sau xóa mềm"),
                    $"Đơn lắp đặt phải ghép chuẩn cột Số EMEI & Biển số và Ghi chú: '{reuseOrdLoaded.CombinedImeiAndPlateDisplay}' | '{reuseOrdLoaded.ExportNotesDisplay}'");
                v7Orders.SupplementCompletedOrderImeis(ownerId, reuseOrdId,
                    reuseOrdLoaded.Lines.Select(l => new V7OrderLineReport(l.Id, l.Imei ?? "", l.PlateNo, l.VinNo)).ToList(),
                    reuseOrdLoaded.ActivatedAt, null, "Ghi chú đơn lắp đặt đã cập nhật");
                Assert(v7Orders.List().First(o => o.Id == reuseOrdId).ExportNotesDisplay == "Ghi chú đơn lắp đặt đã cập nhật",
                    "Cho phép cập nhật Ghi chú trên Đơn lắp đặt đã hoàn thành.");
                var reuseInvCheck = db.Invoices().First(i => i.RefCode == reuseOrdLoaded.Code && i.Type == "SALE");
                Assert(reuseInvCheck.CombinedImeiAndPlate == "860000000000092 · BS: 51H-222.92"
                       && reuseInvCheck.Notes.Contains("Ghi chú đơn lắp đặt đã cập nhật")
                       && reuseInvCheck.Lines is { Count: > 0 }
                       && reuseInvCheck.Lines[0].Description.Contains("860000000000092")
                       && reuseInvCheck.Lines[0].Description.Contains("51H-222.92"),
                    $"Chứng từ Công nợ SALE của Đơn lắp đặt phải có đầy đủ Số EMEI & Biển số và Ghi chú đơn: Combined='{reuseInvCheck.CombinedImeiAndPlate}', Notes='{reuseInvCheck.Notes}'");
                AssertThrows(() => v7Orders.CreateMulti(ownerId, customerId, [new V7OrderLineDraft(imeiProdId, 1, Imei: "860000000000092")],
                    "Kho Q7", "Trùng IMEI đã kích hoạt", false), "Cảnh báo trùng khi IMEI đang kích hoạt thực tế");

                // (F) Kiểm tra đồng bộ xuyên suốt Đơn hàng – Kho – Thiết bị – Kế toán (Chuyển đơn vị Cách 1 bởi Owner trên đơn COMPLETED, Đơn gộp GH7, Xóa mềm đơn số lượng & Chặn xóa/sửa lệch HĐ trên Kế toán):
                // F1. Xóa mềm đơn thương mại hàng số lượng (commOrdId: 2 SP qtyProdId) -> hoàn kho số lượng +2 & hủy HĐ SALE
                var qtyBeforeSoftDelComm = ops.Balances(ownerId).First(b => b.ProductId == qtyProdId && b.WarehouseId == wh1Id).Quantity;
                v7Orders.SoftDeleteOrder(ownerId, commOrdId);
                var qtyAfterSoftDelComm = ops.Balances(ownerId).First(b => b.ProductId == qtyProdId && b.WarehouseId == wh1Id).Quantity;
                Assert(qtyAfterSoftDelComm == qtyBeforeSoftDelComm + 2,
                    $"Xóa mềm đơn thương mại hàng số lượng phải hoàn trả đúng +2 SP về Kho (trước={qtyBeforeSoftDelComm}, sau={qtyAfterSoftDelComm}).");

                // F2. Sửa & Xóa 1 xe trong Đơn gia hạn gộp 2 xe (batchRenRes: GH7-...) -> đồng bộ ngược GH7 + Hóa đơn gộp RENEWAL
                var batchRenDev2 = db.Renewals().First(r => r.ActivationId == dev2.ActivationId && r.Price == 200_000);
                db.UpdateRenewal(batchRenDev2.Id, createdSeller.Id, createdSeller.Name, "HTX", batchRenDev2.StartDate[..10], batchRenDev2.PreviousExpiry, batchRenDev2.EndDate, 250_000, "DEBT");
                var ghOrdAfterEdit = v7Orders.List().First(o => o.Id == batchRenRes.OrderId);
                var ghInvAfterEdit = db.Invoices().First(i => i.RefCode == batchRenRes.OrderCode && i.Type == "RENEWAL");
                Assert(ghOrdAfterEdit.Price == 450_000 && ghInvAfterEdit.Total == 450_000,
                    $"Sửa 1 dòng gia hạn trong đơn gộp GH7 phải đồng bộ Tổng đơn GH7 ({ghOrdAfterEdit.Price:N0}) = Hóa đơn RENEWAL ({ghInvAfterEdit.Total:N0}) = 450.000 ₫.");

                db.DeleteRenewal(batchRenDev2.Id, ownerId);
                var ghOrdAfterDel1 = v7Orders.List().First(o => o.Id == batchRenRes.OrderId);
                var ghInvAfterDel1 = db.Invoices().First(i => i.RefCode == batchRenRes.OrderCode && i.Type == "RENEWAL");
                var ghRemQty = ghOrdAfterDel1.Lines.Sum(l => l.Quantity);
                Assert(ghRemQty == 1 && ghOrdAfterDel1.Price == 200_000 && ghInvAfterDel1.Total == 200_000,
                    $"Xóa 1 xe khỏi đơn gộp GH7 phải giảm Đơn GH7 về 1 xe / 200.000 ₫ và Hóa đơn RENEWAL về 200.000 ₫ (thực tế: Qty={ghRemQty}, Ord={ghOrdAfterDel1.Price}, Inv={ghInvAfterDel1.Total}).");

                // F3. Owner thực hiện Cách 1 (UpdateDeviceActivation đổi đơn vị) trực tiếp trên đơn COMPLETED (reuseOrdId)
                var custGroup2Id = catalog.SaveGroup(ownerId, "CUSTOMER", null, "DL_VIP_SYNC", "Nhóm HTX VIP Test Đồng Bộ");
                catalog.SetCustomerGroupPrice(ownerId, custGroup2Id, imeiProdId, 1_800_000, 1_950_000, 650_000, DateTime.Today.AddDays(-10));
                var cust2Id = catalog.SaveCustomer(ownerId, null, "", "HTX Đồng Bộ Mới", custGroup2Id, "0907777888", "TP.HCM", "Sale Đồng Bộ");
                var reuseDev = db.Devices().First(d => d.Imei == "860000000000092");
                db.UpdateDeviceActivation(reuseDev.ActivationId, reuseDev.ActivatedAt, 12, reuseDev.Plate, reuseDev.VinNo, reuseDev.ExpiresAt,
                    createdSeller.Id, "ACTIVE", "Chủ xe HTX Đồng Bộ", "0907777888", cust2Id, ownerId);
                var reuseOrdAfterTransfer = v7Orders.List().First(o => o.Id == reuseOrdId);
                var reuseSaleInv = db.Invoices().First(i => i.RefCode == reuseOrdAfterTransfer.Code && i.Type == "SALE");
                Assert(reuseOrdAfterTransfer.CustomerId == cust2Id && reuseOrdAfterTransfer.Price == 1_950_000 && reuseSaleInv.Total == 1_950_000,
                    $"Owner chuyển đơn vị Cách 1 trên đơn COMPLETED phải đồng bộ Đơn hàng ({reuseOrdAfterTransfer.Price:N0}) = Hóa đơn SALE ({reuseSaleInv.Total:N0}) = 1.950.000 ₫ theo nhóm giá mới.");

                // F4. Chặn xóa lẻ hoặc sửa lệch tiền chứng từ trên Kế toán khi Đơn hàng gốc đang COMPLETED
                AssertThrows(() => db.DeleteInvoice(reuseSaleInv.Id), "Chặn xóa lẻ chứng từ SALE khi đơn hàng gốc đang hiệu lực");
                AssertThrows(() => db.UpdateCustomInvoice(reuseSaleInv.Id, cust2Id, null, "", "Sửa lệch tiền", imeiProdId, 1, 999_000, reuseSaleInv.DueAt),
                    "Chặn sửa lệch tổng tiền chứng từ SALE khỏi Đơn hàng gốc");

                // F5. Xóa mềm 1 thiết bị trong đơn gộp 2 thiết bị COMPLETED -> đồng bộ giảm trừ Đơn hàng + HĐ SALE + HĐ SERVICE + Hoàn 1 IMEI về IN_STOCK
                db.Receive(imeiProdId, wh1Id, "860000000000093\n860000000000094");
                var multiSyncOrdId = v7Orders.CreateMulti(ownerId, cust2Id,
                    [
                        new V7OrderLineDraft(imeiProdId, 1, Imei: "860000000000093", PlateNo: "51H-000.93"),
                        new V7OrderLineDraft(imeiProdId, 1, Imei: "860000000000094", PlateNo: "51H-000.94")
                    ],
                    "Kho Q7", "Đơn gộp 2 xe test xóa mềm 1 xe", false, "0907777888", null, createdSeller.Name, "HTX Đồng Bộ Mới",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                    deductStock: true, sellerRecordId: createdSeller.Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: true);
                var multiOrdCode = v7Orders.List().First(o => o.Id == multiSyncOrdId).Code;
                var act94 = db.Devices().First(d => d.Imei == "860000000000094");
                db.SoftDeleteDeviceActivation(act94.ActivationId, ownerId);

                var multiOrdAfterDel = v7Orders.List().First(o => o.Id == multiSyncOrdId);
                var multiRemQty = multiOrdAfterDel.Lines.Sum(l => l.Quantity);
                var multiSaleInv = db.Invoices().First(i => i.RefCode == multiOrdCode && i.Type == "SALE");
                var multiSrvInv = db.Invoices().First(i => i.RefCode == multiOrdCode && i.Type == "SERVICE");
                Assert(multiRemQty == 1 && multiOrdAfterDel.Price == 1_950_000 && multiSaleInv.Total == 1_950_000 &&
                       multiOrdAfterDel.InstallerFee == multiSrvInv.Total &&
                       db.Stock().First(s => s.Imei == "860000000000094").Status == "IN_STOCK",
                    $"Xóa mềm 1 xe trong đơn gộp 2 xe phải đồng bộ Đơn hàng (Qty={multiRemQty}, Price={multiOrdAfterDel.Price}, Fee={multiOrdAfterDel.InstallerFee}) = HĐ SALE ({multiSaleInv.Total}) + HĐ Kỹ thuật ({multiSrvInv.Total}) & hoàn 860000000000094 về IN_STOCK.");

                // F6. Kiểm tra xuất kho chéo mã Nasa (SP000019 trong kho -> đơn đặt mã Nasa khác ID) không vướng Trigger validate_inventory_product / validate_activation_product
                var nasaSkuA = productMaster.Save(ownerId, new ProductMaster.ProductDraft(null, prodGroupId, "Nasa GPS 4G nano", "GOODS", "Bộ", true, 12, CustomSku: "SP000019"));
                var nasaProdAId = productMaster.Products().First(p => p.Sku == nasaSkuA).Id;
                db.Receive(nasaProdAId, wh1Id, "1200009999");
                var nasaOrdId = v7Orders.CreateMulti(ownerId, cust2Id,
                    [new V7OrderLineDraft(imeiProdId, 1, CustomUnitPrice: 850_000)],
                    "Kho Q7", "Test Nasa chéo mã hoàn thành", false, "0907777888", null, createdSeller.Name, "HTX Nasa",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                    deductStock: true, sellerRecordId: createdSeller.Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: false);
                v7Orders.Report(ownerId, nasaOrdId, "1200009999", "51H-999.99", "Xe Nasa chéo mã");
                v7Orders.Complete(ownerId, nasaOrdId);
                Assert(db.Devices().Any(d => d.Imei == "1200009999" && d.Plate == "51H-999.99"), "Hoàn tất đơn chéo mã IMEI không vướng Trigger validate_inventory_product / validate_activation_product.");
                v7Orders.SoftDeleteOrder(ownerId, nasaOrdId);
                Assert(db.Stock().First(s => s.Imei == "1200009999").Status == "IN_STOCK", "Hoàn kho IMEI Nasa sau xóa mềm chuẩn xác.");

                // F7. Nhân viên thường (staffUserId) được phép cập nhật Thời gian gia hạn (Ngày hết hạn) & thông tin thiết bị, có ghi Log chi tiết Trước -> Sau
                Assert(auth.AllowedPermissions(staffUserId).Contains(Permissions.DevicesUpdate), "Nhân viên phải có quyền cập nhật hạn & thông tin thiết bị (devices.update).");
                var staffTargetDev = db.Devices().First(d => d.Imei == "860000000000092");
                var oldExpBeforeStaff = staffTargetDev.ExpiresAt;
                var newExpByStaff = DateTime.Parse(oldExpBeforeStaff).AddMonths(3).ToString("yyyy-MM-dd");
                db.UpdateDeviceActivation(
                    staffTargetDev.ActivationId,
                    staffTargetDev.ActivatedAt,
                    12,
                    "51H-888.92",
                    "SK-NV-UPDATE",
                    newExpByStaff,
                    createdSeller.Id,
                    "ACTIVE",
                    "Chủ xe NV Cập nhật",
                    "0908889999",
                    null,
                    staffUserId);
                var afterStaffDev = db.Devices().First(d => d.ActivationId == staffTargetDev.ActivationId);
                Assert(afterStaffDev.ExpiresAt == newExpByStaff && afterStaffDev.Plate == "51H-888.92" && afterStaffDev.OwnerName == "Chủ xe NV Cập nhật",
                    "Nhân viên cập nhật Ngày hết hạn & thông tin thiết bị chưa được lưu đúng.");

                // Chặn nhân viên thường đổi Đơn vị / HTX theo Cách 1
                AssertThrows(() => db.UpdateDeviceActivation(staffTargetDev.ActivationId, afterStaffDev.ActivatedAt, 12, afterStaffDev.Plate, afterStaffDev.VinNo, afterStaffDev.ExpiresAt,
                    createdSeller.Id, "ACTIVE", afterStaffDev.OwnerName, afterStaffDev.OwnerPhone, customerId, staffUserId),
                    "Chặn nhân viên thường chuyển đổi đơn vị quản lý theo Cách 1");

                // Kiểm chứng bắt buộc ghi Log đầy đủ vào cả audit_logs (Trước -> Sau + Tên nhân viên) và activity_events (JSON Trigger)
                using (var logConn = new SqliteConnection($"Data Source={dbPath};Foreign Keys=True"))
                {
                    logConn.Open();
                    using var logCmd = logConn.CreateCommand();
                    logCmd.CommandText = "SELECT COALESCE(details,'') FROM audit_logs WHERE action='UPDATE_ACTIVATION' AND entity='ACTIVATION' AND entity_id=$id AND actor_user_id=$u ORDER BY id DESC LIMIT 1";
                    logCmd.Parameters.AddWithValue("$id", staffTargetDev.ActivationId);
                    logCmd.Parameters.AddWithValue("$u", staffUserId);
                    var logDetails = Convert.ToString(logCmd.ExecuteScalar()) ?? "";
                    Assert(logDetails.Contains($"{oldExpBeforeStaff} → {newExpByStaff}") && logDetails.Contains("nv_kho_test") && logDetails.Contains("51H-888.92"),
                        $"Nhật ký audit_logs chưa ghi đầy đủ thông tin Trước → Sau của nhân viên: '{logDetails}'");

                    var evtCnt = audit.Count(table: "activations", key: $"{{\"id\":{staffTargetDev.ActivationId}}}", action: "UPDATE", actor: "nv_kho_test");
                    Assert(evtCnt >= 1, "Bảng activity_events chưa lưu vết JSON UPDATE khi nhân viên cập nhật thiết bị.");
                }

                // F8. Nhân viên (staffUserId) lập Đơn gia hạn GH7 rồi cập nhật lại Thời gian gia hạn (Ngày hết hạn) & thông tin trực tiếp trên Đơn GH7 + Lịch sử gia hạn, đồng bộ Thiết bị & Kế toán + ghi Log đầy đủ
                var staffGhRes = v7Orders.CreateRenewalOrder(
                    staffUserId,
                    null,
                    [new V7RenewalLineDraft(staffTargetDev.ActivationId, CustomPriceVnd: 740_000, CustomNewExpiry: "2028-06-15", NewPlateNo: "51H-888.92")],
                    durationMonths: 12,
                    sourceType: "TNM",
                    paymentMethod: "DEBT",
                    sellerRecordId: createdSeller.Id,
                    notes: "Đơn GH nhân viên tạo");
                var staffGhOrder = v7Orders.List().First(o => o.Id == staffGhRes.OrderId);
                Assert(staffGhOrder.Lines.Count == 1 && staffGhOrder.Lines[0].NewExpiry == "2028-06-15", "Đơn gia hạn GH7 vừa tạo phải có hạn 2028-06-15.");

                AssertThrows(() => v7Orders.UpdateRenewalOrder(
                    staffUserId,
                    staffGhOrder.Id,
                    staffGhOrder.ActivatedAt,
                    createdSeller.Id,
                    createdSeller.Name,
                    "Nhân viên kho cố chỉnh giá GH7",
                    [new V7RenewalOrderLineUpdate(staffGhOrder.Lines[0].Id, staffGhOrder.Lines[0].PrevExpiry, "2028-09-30", 780_000, "51H-888.99", "Chủ xe GH Mới")]),
                    "Chặn nhân viên kho chưa được cấp quyền điều chỉnh Đơn gia hạn GH7 đã hoàn thành");

                var updatedGhMsg = v7Orders.UpdateRenewalOrder(
                    testAccId,
                    staffGhOrder.Id,
                    staffGhOrder.ActivatedAt,
                    createdSeller.Id,
                    createdSeller.Name,
                    "Kế toán chỉnh lại giá & hạn GH7",
                    [new V7RenewalOrderLineUpdate(staffGhOrder.Lines[0].Id, staffGhOrder.Lines[0].PrevExpiry, "2028-09-30", 780_000, "51H-888.99", "Chủ xe GH Mới")]);
                Assert(updatedGhMsg.Contains("2028-06-15 → 2028-09-30"), $"Thông báo cập nhật Đơn GH7 chưa chuẩn: {updatedGhMsg}");

                var devAfterGhEdit = db.Devices().First(d => d.ActivationId == staffTargetDev.ActivationId);
                var staffGhInvAfterEdit = db.Invoices().First(i => i.RefCode == staffGhOrder.Code && i.Type == "RENEWAL");
                Assert(devAfterGhEdit.ExpiresAt == "2028-09-30" && devAfterGhEdit.Plate == "51H-888.99" && staffGhInvAfterEdit.Total == 780_000,
                    $"Cập nhật Đơn GH7 phải đồng bộ sang Thiết bị ({devAfterGhEdit.ExpiresAt}, {devAfterGhEdit.Plate}) & Hóa đơn KT ({staffGhInvAfterEdit.Total}).");

                var devLogs = db.DeviceAuditLogs(staffTargetDev.ActivationId);
                Assert(devLogs.Any(l => l.Action == "UPDATE_RENEWAL_ORDER" && l.Details.Contains("2028-06-15 → 2028-09-30") && l.Details.Contains("ke_toan_test")),
                    "DeviceAuditLogs phải hiển thị đầy đủ lịch sử Kế toán cập nhật Ngày hết hạn & giá từ Đơn gia hạn GH7.");

                var targetRenRow = db.Renewals().First(r => r.OrderCode == staffGhRes.OrderCode);
                AssertThrows(() => db.UpdateRenewal(targetRenRow.Id, createdSeller.Id, createdSeller.Name, "TNM", targetRenRow.StartDate, targetRenRow.PreviousExpiry, "2028-12-31", 790_000, "DEBT", staffUserId),
                    "Chặn nhân viên kho điều chỉnh đợt gia hạn đã hoàn thành");
                db.UpdateRenewal(targetRenRow.Id, createdSeller.Id, createdSeller.Name, "TNM", targetRenRow.StartDate, targetRenRow.PreviousExpiry, "2028-12-31", 790_000, "DEBT", testAccId);
                Assert(db.Devices().First(d => d.ActivationId == staffTargetDev.ActivationId).ExpiresAt == "2028-12-31",
                    "Kế toán sửa hạn & giá trực tiếp trên đợt gia hạn (UpdateRenewal) phải đồng bộ sang Ngày hết hạn thiết bị.");
                Assert(db.DeviceAuditLogs(staffTargetDev.ActivationId).Any(l => l.Action == "UPDATE_RENEWAL" && l.Details.Contains("2028-09-30 → 2028-12-31") && l.Details.Contains("ke_toan_test")),
                    "UpdateRenewal phải ghi Log Trước → Sau kèm tên Kế toán vào DeviceAuditLogs.");

                // F9. Nhân viên CSKH / Kế toán / Quản lý / Admin / Owner được phép chuyển đổi Đại lý / HTX / Khách lẻ ngay lập tức -> Tự cập nhật customer_id, agency_name, stock_units.customer_id, seller_id & tính lại toàn bộ Giá bán / Giá gia hạn + ghi Log Trước -> Sau
                var cskhRoleId = auth.AllRoles().First(r => r.Code == "CSKH").Id;
                auth.CreateUser(ownerId, "cskh_nv_test", "Nhân viên CSKH Test", "CskhPass2026", [cskhRoleId], new Dictionary<string, string>());
                var cskhUserId = auth.AllUsers().First(u => u.Username == "cskh_nv_test").Id;
                var keToanUserId = auth.AllUsers().First(u => u.Username == "ke_toan_test").Id;
                Assert(db.CanTransferDeviceMethod1User(cskhUserId) && db.CanTransferDeviceMethod1User(keToanUserId),
                    "Nhân viên CSKH và Kế toán phải được cấp quyền chuyển đổi Đại lý / HTX / Khách lẻ.");

                var seller2Id = catalog.SaveSeller(ownerId, null, "", "Trần Sale Mới", "0905556666", "Kinh doanh", 50_000, 30_000, "");
                var custGroup3Id = catalog.SaveGroup(ownerId, "CUSTOMER", null, "KH_LE_VIP", "Nhóm Khách Lẻ / HTX Giá Mới");
                catalog.SetCustomerGroupPrice(ownerId, custGroup3Id, imeiProdId, 1_700_000, 1_850_000, 720_000, DateTime.Today.AddDays(-10));
                var cust3Id = catalog.SaveCustomer(ownerId, null, "", "Khách lẻ Nguyễn Văn Đổi Mới", custGroup3Id, "0903334444", "Cần Thơ", "Trần Sale Mới", sellerId: seller2Id);

                var transferMsg = db.UpdateDeviceActivation(
                    staffTargetDev.ActivationId,
                    devAfterGhEdit.ActivatedAt,
                    12,
                    devAfterGhEdit.Plate,
                    devAfterGhEdit.VinNo,
                    "2028-12-31",
                    null, // để tự động lấy seller2Id của Khách hàng mới
                    "ACTIVE",
                    "Nguyễn Văn Đổi Mới",
                    "0903334444",
                    cust3Id,
                    cskhUserId,
                    syncUnpaidOrdersAndInvoices: true);

                var devAfterCskhTransfer = db.Devices().First(d => d.ActivationId == staffTargetDev.ActivationId);
                Assert(devAfterCskhTransfer.CustomerId == cust3Id &&
                       devAfterCskhTransfer.AgencyName == "Khách lẻ Nguyễn Văn Đổi Mới" &&
                       devAfterCskhTransfer.SellerId == seller2Id &&
                       devAfterCskhTransfer.RenewalPriceVnd == 720_000,
                    $"Chuyển KH bởi CSKH chưa đồng bộ đủ trường: Cust={devAfterCskhTransfer.CustomerId}, Agency={devAfterCskhTransfer.AgencyName}, Seller={devAfterCskhTransfer.SellerId}, RenPrice={devAfterCskhTransfer.RenewalPriceVnd}");

                using (var chkConn = new SqliteConnection($"Data Source={dbPath};Foreign Keys=True"))
                {
                    chkConn.Open();
                    using var sc = chkConn.CreateCommand();
                    sc.CommandText = "SELECT COALESCE(customer_id,0) FROM stock_units WHERE imei='860000000000092' AND deleted_at IS NULL";
                    var unitCustId = Convert.ToInt64(sc.ExecuteScalar());
                    Assert(unitCustId == cust3Id, $"stock_units.customer_id phải tự động cập nhật sang {cust3Id} (thực tế: {unitCustId}).");
                }

                var saleOrdAfterCskh = v7Orders.List().First(o => o.Id == reuseOrdId);
                var saleInvAfterCskh = db.Invoices().First(i => i.RefCode == saleOrdAfterCskh.Code && i.Type == "SALE");
                var ghInvAfterCskh = db.Invoices().First(i => i.RefCode == staffGhOrder.Code && i.Type == "RENEWAL");
                Assert(saleOrdAfterCskh.CustomerId == cust3Id && saleOrdAfterCskh.Price == 1_850_000 && saleInvAfterCskh.Total == 1_850_000,
                    $"Đơn lắp & HĐ SALE OPEN phải tự tính lại sang Giá có lắp 1.850.000 ₫ của Nhóm KH mới (Ord={saleOrdAfterCskh.Price}, Inv={saleInvAfterCskh.Total}).");
                Assert(ghInvAfterCskh.Total > 0 && v7Orders.List().First(o => o.Id == staffGhOrder.Id).CustomerId == cust3Id,
                    "Đơn gia hạn GH7 & HĐ RENEWAL OPEN phải tự chuyển sang Khách hàng mới và tính lại giá.");

                var trLogs = db.DeviceAuditLogs(staffTargetDev.ActivationId);
                Assert(trLogs.Any(l => l.Action == "TRANSFER_DEVICE" && l.Details.Contains("cskh_nv_test") && l.Details.Contains("HTX Đồng Bộ Mới") && l.Details.Contains("Khách lẻ Nguyễn Văn Đổi Mới") && l.Details.Contains($"{1_950_000:N0}") && l.Details.Contains($"{1_850_000:N0}")),
                    $"TRANSFER_DEVICE log phải ghi rõ Trước → Sau tên nhân viên CSKH, KH cũ → mới và Giá cũ → mới (msg={transferMsg}).");

                // F10. Kiểm tra độc lập Tick 'Không trừ tồn kho' với ĐV lắp đặt nội bộ + Chặn trừ chéo mã 0 tồn + Đổi chế độ Trừ kho <-> Không trừ kho trên đơn hoàn tất
                var nasaStockStart = db.Products().First(p => p.Id == nasaProdAId).StockInHand;
                Assert(nasaStockStart == 1, $"Tồn đầu SP000019 test phải bằng 1 (thực tế: {nasaStockStart}).");

                // F10-A: Đơn ĐV lắp đặt nội bộ (partner=false, có nhân sự kỹ thuật) tích 'Không trừ tồn kho' (deductStock=false) -> KHÔNG trừ kho TNM
                var intNoDeductOrdId = v7Orders.CreateMulti(cskhUserId, cust3Id,
                    [new V7OrderLineDraft(nasaProdAId, 1, CustomUnitPrice: 700_000, Imei: "888899990001", PlateNo: "50F-999.01")],
                    "Quận 12", "Đơn ĐV nội bộ lắp nhưng Không trừ kho", false, "0903334444", null, "Trần Sale Mới", "KH Nội bộ Không trừ kho",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                    deductStock: false, sellerRecordId: seller2Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: false);
                v7Orders.Complete(cskhUserId, intNoDeductOrdId);
                var nasaStockAfterNoDeduct = db.Products().First(p => p.Id == nasaProdAId).StockInHand;
                Assert(nasaStockAfterNoDeduct == nasaStockStart,
                    $"Đơn ĐV lắp đặt nội bộ tích 'Không trừ tồn kho' tuyệt đối không được làm giảm tồn kho (trước={nasaStockStart}, sau={nasaStockAfterNoDeduct}).");

                // F10-B: Chặn trừ chéo ngầm từ mã SP Tồn = 0 sang SP000019 khi chưa nhập IMEI và bật Trừ tồn kho
                var dxZeroSku = productMaster.Save(ownerId, new ProductMaster.ProductDraft(null, prodGroupId, "Định vị Nasa - TNM (Test 0 Tồn)", "GOODS", "Bộ", true, 12, CustomSku: "DX00999"));
                var dxZeroProdId = productMaster.Products().First(p => p.Sku == dxZeroSku).Id;
                long badCrossOrd = 0;
                AssertThrows(() =>
                {
                    badCrossOrd = v7Orders.CreateMulti(cskhUserId, cust3Id,
                        [new V7OrderLineDraft(dxZeroProdId, 1, CustomUnitPrice: 700_000)],
                        "Quận 12", "Đơn DX00999 tồn 0 không IMEI", false, "0903334444", null, "Trần Sale Mới", "KH Test Chéo Mã",
                        durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                        deductStock: true, sellerRecordId: seller2Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: false);
                    v7Orders.Complete(cskhUserId, badCrossOrd);
                }, "Chặn trừ chéo ngầm từ SP Tồn=0 sang SP000019 khi không nhập IMEI");
                if (badCrossOrd > 0) v7Orders.SoftDeleteOrder(ownerId, badCrossOrd);
                Assert(db.Products().First(p => p.Id == nasaProdAId).StockInHand == nasaStockStart,
                    "Sau khi chặn đơn Tồn=0, tồn kho SP000019 phải giữ nguyên.");

                // F10-C: Đổi chế độ Trừ kho <-> Không trừ kho trên đơn hoàn tất CHỜ-NHẬP-IMEI đang giữ IMEI thật trong kho (1200009999) bởi CSKH & Kế toán
                var holdRealOrdId = v7Orders.CreateMulti(cskhUserId, cust3Id,
                    [new V7OrderLineDraft(nasaProdAId, 1, CustomUnitPrice: 700_000)],
                    "Quận 12", "Đơn giữ IMEI thật chờ bổ sung", false, "0903334444", null, "Trần Sale Mới", "KH Toggle Chờ IMEI",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                    deductStock: true, sellerRecordId: seller2Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: false);
                v7Orders.Complete(cskhUserId, holdRealOrdId);
                Assert(db.Products().First(p => p.Id == nasaProdAId).StockInHand == nasaStockStart - 1,
                    "Đơn Trừ tồn kho hoàn tất phải giảm -1 tồn kho SP000019.");

                var toggleOffMsg1 = v7Orders.ToggleCompletedOrderStockDeduction(cskhUserId, holdRealOrdId, deductStock: false, warehouseId: wh1Id);
                Assert(db.Products().First(p => p.Id == nasaProdAId).StockInHand == nasaStockStart &&
                       db.Stock().First(s => s.Imei == "1200009999").Status == "IN_STOCK",
                    $"Chuyển đơn CHỜ-NHẬP-IMEI sang Không trừ tồn kho phải hoàn trả cả IMEI vật lý thật 1200009999 về IN_STOCK ({toggleOffMsg1}).");

                var toggleOnMsg1 = v7Orders.ToggleCompletedOrderStockDeduction(keToanUserId, holdRealOrdId, deductStock: true, warehouseId: wh1Id);
                Assert(db.Products().First(p => p.Id == nasaProdAId).StockInHand == nasaStockStart - 1,
                    $"Chuyển ngược đơn sang Trừ tồn kho bởi Kế toán phải xuất lại -1 từ Kho ({toggleOnMsg1}).");

                // F10-D: Đổi chế độ Trừ kho -> Không trừ kho -> Trừ kho trên đơn hoàn tất ĐÃ KÍCH HOẠT IMEI (reuseOrdId: 860000000000092)
                var imeiProdStockBefore = db.Products().First(p => p.Id == imeiProdId).StockInHand;
                v7Orders.ToggleCompletedOrderStockDeduction(cskhUserId, reuseOrdId, deductStock: false, warehouseId: wh1Id);
                var imeiProdStockMid = db.Products().First(p => p.Id == imeiProdId).StockInHand;
                Assert(imeiProdStockMid == imeiProdStockBefore + 1 && db.Devices().Any(d => d.Imei == "860000000000092" && !d.IsPreDeclared),
                    $"Chuyển đơn đã kích hoạt IMEI sang Không trừ tồn kho phải hoàn +1 suất về Kho trong khi xe 860000000000092 vẫn hoạt động bình thường (trước={imeiProdStockBefore}, sau={imeiProdStockMid}).");

                v7Orders.ToggleCompletedOrderStockDeduction(keToanUserId, reuseOrdId, deductStock: true, warehouseId: wh1Id);
                var imeiProdStockEnd = db.Products().First(p => p.Id == imeiProdId).StockInHand;
                Assert(imeiProdStockEnd == imeiProdStockBefore && db.Devices().Any(d => d.Imei == "860000000000092" && !d.IsPreDeclared),
                    $"Chuyển ngược đơn đã kích hoạt IMEI sang Trừ tồn kho phải trừ lại -1 suất Kho mà xe vẫn giữ nguyên (cuối={imeiProdStockEnd}).");

                // Dọn 2 đơn test F10 để giữ nguyên số lượng Active trên Dashboard ở bước #15 (& kiểm chứng xóa mềm đơn INTERNAL Không trừ kho không cộng thừa tồn kho!)
                v7Orders.SoftDeleteOrder(ownerId, holdRealOrdId);
                v7Orders.SoftDeleteOrder(ownerId, intNoDeductOrdId);
                Assert(db.Products().First(p => p.Id == nasaProdAId).StockInHand == nasaStockStart,
                    "Xóa mềm đơn INTERNAL Không trừ tồn kho không được cộng thừa tồn kho.");

                // F11. Kiểm chứng truy vấn chi tiết khi nhấp đúp bảng Tổng hợp tồn kho theo sản phẩm (cả SP IMEI & SP Số lượng)
                var imeiDetailRows = db.ProductImeiDetails(imeiProdId);
                Assert(imeiDetailRows.Count > 0 && imeiDetailRows.Any(x => x.Imei == "860000000000092" && !string.IsNullOrWhiteSpace(x.PlateNo) && !string.IsNullOrWhiteSpace(x.OrderCode)),
                    "ProductImeiDetails phải trả về đầy đủ IMEI, biển số và mã đơn hàng liên kết khi nhấp đúp xem chi tiết.");
                var (qtyLocs, qtyMoves) = db.ProductQuantityDetails(qtyProdId);
                Assert(qtyLocs.Count > 0 && qtyMoves.Count > 0,
                    "ProductQuantityDetails phải trả về đầy đủ tồn theo vị trí và lịch sử phiếu nhập/xuất khi nhấp đúp xem chi tiết.");

                var instStats = catalog.Installers().First(i => i.Id == installerId);
                var instLogs = catalog.InstallerWorkLogs(installerId);
                Assert(instStats.CompletedOrders > 0 && instStats.CompletedDevices > 0 && instLogs.Count >= instStats.CompletedOrders && instLogs.Any(x => x.OrderId > 0 && !string.IsNullOrWhiteSpace(x.OrderCode) && !string.IsNullOrWhiteSpace(x.DisplayTime)),
                    $"Chi tiết Người lắp đặt phải thống kê đầy đủ số đơn ({instStats.CompletedOrders}), số thiết bị ({instStats.CompletedDevices}) và nhật ký từng đơn/sản phẩm/thời gian ({instLogs.Count} dòng).");

                // Kiểm chứng đối chiếu Công lắp hoàn thành vs Đã chi (Đơn chi Kế toán) - Còn lại & Danh sách khoản chi cá nhân Kỹ thuật
                var paidBeforeExtra = instStats.PaidAmountVnd;
                var techCatId = db.ExpenseCategories(false, "OUT").First(c => c.Code == "CHI_CONG_LAP").Id;
                var extraTechVoucherId = db.SaveExpenseVoucher(null, techCatId, "CASH", 100_000, null, instStats.Name, null, null, null, installerId, null, null, "DOT-T12", "Chi bổ sung công lắp đặt đợt T12", "OUT");
                var instStatsAfterPay = catalog.Installers().First(i => i.Id == installerId);
                var instDisbs = catalog.InstallerDisbursements(installerId);
                Assert(paidBeforeExtra >= 300_000 &&
                       instStatsAfterPay.PaidAmountVnd == paidBeforeExtra + 100_000 &&
                       instStatsAfterPay.RemainingFeeVnd == instStatsAfterPay.TotalInstallerFeeVnd - instStatsAfterPay.PaidAmountVnd &&
                       instDisbs.Any(d => d.PaymentId == extraTechVoucherId && d.AmountVnd == 100_000 && d.Notes.Contains("Chi bổ sung công lắp đặt đợt T12")),
                    $"Đối chiếu Đã chi & Còn lại cho Người lắp đặt không khớp: Fee={instStatsAfterPay.TotalInstallerFeeVnd}, Paid={instStatsAfterPay.PaidAmountVnd}, Rem={instStatsAfterPay.RemainingFeeVnd}, Disbs={instDisbs.Count}");

                // F12. Kiểm chứng luồng đối khớp 2 chiều giữa Kế toán (nhập lô IMEI / đơn lô CHỜ-NHẬP-IMEI) và CSKH (báo đơn trước -> lắp thực xong mới có BSX + IMEI)
                var sp19BaseStock = db.Products().First(p => p.Id == nasaProdAId).StockInHand; // = 1 (1200009999)

                // F12-A: Kế toán nhập lô 3 thiết bị vào Kho SP000019 -> CSKH tạo đơn chưa biết IMEI (kể cả chọn mã 0 tồn hoặc tích Không trừ kho) -> Lắp xong nhập BSX + IMEI & lưu hoàn thành
                db.ActorId = keToanUserId;
                db.Receive(nasaProdAId, wh1Id, "1200010001\n1200010002\n1200010003", supplierId: supplierId, unitCostOverride: 500_000);
                db.ActorId = ownerId;
                Assert(db.Products().First(p => p.Id == nasaProdAId).StockInHand == sp19BaseStock + 3,
                    "Kế toán nhập lô 3 IMEI phải tăng tồn kho SP000019 thêm +3.");

                // CSKH tạo đơn #1 chưa có IMEI (tích Không trừ kho + chọn mã DX00999 khác SP000019), sau khi lắp xong nhập BSX + IMEI 1200010001 trong lô của Kế toán -> Lưu & Hoàn thành mượt, tự khớp trừ 1 máy trong Kho
                var cskhOrd1 = v7Orders.CreateMulti(cskhUserId, cust3Id,
                    [new V7OrderLineDraft(dxZeroProdId, 1, CustomUnitPrice: 700_000)],
                    "Bình Tân", "CSKH báo đơn trước khi biết IMEI", false, "0903334444", null, "Trần Sale Mới", "Chủ xe Lô KT 01",
                    durationMonths: 12, warehouseId: wh1Id, partner: true, installer: "Hãng lắp đặt", installerEmployeeId: null,
                    deductStock: false, sellerRecordId: seller2Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: false);
                var cskhOrd1LineId = v7Orders.List().First(o => o.Id == cskhOrd1).Lines[0].Id;
                v7Orders.ReportLines(cskhUserId, cskhOrd1, [new V7OrderLineReport(cskhOrd1LineId, "1200010001", "51H-100.01", "Xe lắp thực tế 01")]);
                v7Orders.Complete(cskhUserId, cskhOrd1);
                var cskhOrd1After = v7Orders.List().First(o => o.Id == cskhOrd1);
                Assert(cskhOrd1After.Status == "COMPLETED" && cskhOrd1After.DeductStock &&
                       db.Devices().Any(d => d.Imei == "1200010001" && d.Plate == "51H-100.01") &&
                       db.Products().First(p => p.Id == nasaProdAId).StockInHand == sp19BaseStock + 2,
                    "CSKH nhập BSX + IMEI sau khi lắp phải hoàn thành mượt, kích hoạt đúng BSX 51H-100.01 và tự đối khớp trừ 1 máy trong Kho Kế toán.");

                // CSKH tạo đơn #2 hoàn thành trước (CHỜ-NHẬP-IMEI), sau đó nhận BSX + IMEI 1200010002 về bấm Lưu bổ sung -> Không chặn, không trừ kho lần 2, đồng bộ HĐ SALE
                var cskhOrd2 = v7Orders.CreateMulti(cskhUserId, cust3Id,
                    [new V7OrderLineDraft(nasaProdAId, 1, CustomUnitPrice: 700_000)],
                    "Bình Tân", "Đơn hoàn thành trước chờ bổ sung BSX + IMEI", false, "0903334444", null, "Trần Sale Mới", "Chủ xe Lô KT 02",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                    deductStock: true, sellerRecordId: seller2Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: false);
                v7Orders.Complete(cskhUserId, cskhOrd2);
                Assert(db.Products().First(p => p.Id == nasaProdAId).StockInHand == sp19BaseStock + 1, "Hoàn thành đơn chờ IMEI trừ trước 1 suất Kho.");
                var cskhOrd2LineId = v7Orders.List().First(o => o.Id == cskhOrd2).Lines[0].Id;
                // Chốt ERP #2 trên đơn hoàn tất đã trừ kho: gõ nhầm mã IMEI ngoài kho (1200099999) phải bị chặn ngay để tránh sai lệch kho & xe!
                AssertThrows(() => v7Orders.SupplementCompletedOrderImeis(cskhUserId, cskhOrd2,
                    [new V7OrderLineReport(cskhOrd2LineId, "1200099999", "51H-100.02", "Xe gõ nhầm IMEI")]),
                    "Chặn gõ nhầm mã IMEI không tồn tại trong Kho trên đơn đã trừ tồn kho");

                var suppCnt = v7Orders.SupplementCompletedOrderImeis(cskhUserId, cskhOrd2,
                    [new V7OrderLineReport(cskhOrd2LineId, "1200010002", "51H-100.02", "Xe lắp thực tế 02")],
                    notes: "Đã nhận BSX + IMEI từ thợ");
                var cskhOrd2After = v7Orders.List().First(o => o.Id == cskhOrd2);
                var cskhOrd2Inv = db.Invoices().First(i => i.RefCode == cskhOrd2After.Code && i.Type == "SALE");
                Assert(suppCnt == 1 &&
                       db.Devices().Any(d => d.Imei == "1200010002" && d.Plate == "51H-100.02") &&
                       db.Products().First(p => p.Id == nasaProdAId).StockInHand == sp19BaseStock + 1 &&
                       cskhOrd2Inv.Notes.Contains("1200010002") && cskhOrd2Inv.Notes.Contains("51H-100.02"),
                    "CSKH bổ sung BSX + IMEI chuẩn trong Kho trên đơn hoàn thành phải lưu mượt, không trừ kho lần 2 và đồng bộ sang Hóa đơn SALE.");

                // F12-B: Kiểm chứng Chốt ERP #1 (Chống tính trùng công nợ 2 đơn trên đơn lô có tiền > 0 ₫, nhưng vẫn cho phép tiếp nhận từ đơn giữ chỗ 0 ₫!)
                // Hiện còn 2 máy trong kho (1200010003 và 1200009999). Lập 1 đơn lô CÓ TIỀN giữ 1 máy + 1 đơn giữ chỗ 0 ₫ giữ máy còn lại -> IN_STOCK = 0.
                var ktPaidBatchOrd = v7Orders.CreateMulti(keToanUserId, cust3Id,
                    [new V7OrderLineDraft(nasaProdAId, 1, CustomUnitPrice: 650_000)],
                    "Kho Q7", "KT xuất bán lô có thu tiền 650k", false, "0903334444", null, "Trần Sale Mới", "Đại lý mua đứt",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Bán thương mại", installerEmployeeId: null,
                    deductStock: true, sellerRecordId: seller2Id, noInstallFee: true, orderKind: "COMMERCIAL", completeImmediately: true);
                var ktZeroHoldOrd = v7Orders.CreateMulti(keToanUserId, cust3Id,
                    [new V7OrderLineDraft(nasaProdAId, 1, CustomUnitPrice: 0)],
                    "Kho Q7", "KT giữ chỗ tạm ứng 0đ", false, "0903334444", null, "Trần Sale Mới", "Đại lý ký gửi 0đ",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Xuất tạm 0đ", installerEmployeeId: null,
                    deductStock: true, sellerRecordId: seller2Id, noInstallFee: true, orderKind: "COMMERCIAL", completeImmediately: true);
                Assert(db.Products().First(p => p.Id == nasaProdAId).StockInHand == 0, "Sau 2 đơn giữ hết máy, IN_STOCK của SP000019 bằng 0.");

                string paidHeldImei, zeroHeldImei;
                using (var hc = new SqliteConnection($"Data Source={dbPath};Foreign Keys=True"))
                {
                    hc.Open();
                    using var cmd1 = hc.CreateCommand();
                    cmd1.CommandText = "SELECT u.imei FROM v7_order_lines l JOIN stock_units u ON u.id=l.stock_unit_id WHERE l.order_id=$o LIMIT 1";
                    cmd1.Parameters.AddWithValue("$o", ktPaidBatchOrd);
                    paidHeldImei = Convert.ToString(cmd1.ExecuteScalar()) ?? "";
                    using var cmd2 = hc.CreateCommand();
                    cmd2.CommandText = "SELECT u.imei FROM v7_order_lines l JOIN stock_units u ON u.id=l.stock_unit_id WHERE l.order_id=$o LIMIT 1";
                    cmd2.Parameters.AddWithValue("$o", ktZeroHoldOrd);
                    zeroHeldImei = Convert.ToString(cmd2.ExecuteScalar()) ?? "";
                }

                // B1: CSKH tạo đơn lẻ mới có tiền (700k) lấy trúng IMEI đang nằm trong đơn lô ĐÃ TÍNH TIỀN (650k) -> Phải CHẶN chống tính trùng công nợ 2 lần!
                var cskhDupBillOrd = v7Orders.CreateMulti(cskhUserId, cust3Id,
                    [new V7OrderLineDraft(dxZeroProdId, 1, CustomUnitPrice: 700_000)],
                    "Thủ Đức", "Đơn lẻ cố lấy máy của đơn lô đã thu tiền", false, "0903334444", null, "Trần Sale Mới", "Chủ xe Trùng Tiền",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                    deductStock: false, sellerRecordId: seller2Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: false);
                var dupBillLineId = v7Orders.List().First(o => o.Id == cskhDupBillOrd).Lines[0].Id;
                v7Orders.ReportLines(cskhUserId, cskhDupBillOrd, [new V7OrderLineReport(dupBillLineId, paidHeldImei, "51H-100.03", "Xe thuộc lô đã thu tiền")]);
                AssertThrows(() => v7Orders.Complete(cskhUserId, cskhDupBillOrd),
                    "Chặn rút ngầm IMEI từ đơn lô đã ghi nhận công nợ (> 0 ₫) sang đơn mới gây tính tiền 2 lần");
                v7Orders.SoftDeleteOrder(ownerId, cskhDupBillOrd);

                // Thay vào đó, CSKH mở đúng đơn lô đã thu tiền (ktPaidBatchOrd) điền BSX + IMEI -> Lưu & kích hoạt mượt mà, chỉ 1 công nợ duy nhất!
                var ktPaidBatchLineId = v7Orders.List().First(o => o.Id == ktPaidBatchOrd).Lines[0].Id;
                v7Orders.SupplementCompletedOrderImeis(cskhUserId, ktPaidBatchOrd,
                    [new V7OrderLineReport(ktPaidBatchLineId, paidHeldImei, "51H-100.03", "Điền BSX trực tiếp vào đơn lô")]);
                Assert(db.Devices().Any(d => d.Imei == paidHeldImei && d.Plate == "51H-100.03"),
                    "Điền BSX + IMEI trực tiếp vào đơn lô đã thu tiền phải kích hoạt xe chuẩn xác.");

                // B2: Ngược lại, với đơn giữ chỗ 0 ₫ (ktZeroHoldOrd), CSKH lập đơn lắp đặt lẻ thu tiền thật (700k) lấy zeroHeldImei -> Cho phép tiếp nhận mượt mà, không trừ âm kho, không trùng công nợ!
                var cskhOrdFromZeroBatch = v7Orders.CreateMulti(cskhUserId, cust3Id,
                    [new V7OrderLineDraft(dxZeroProdId, 1, CustomUnitPrice: 700_000)],
                    "Thủ Đức", "CSKH báo đơn lẻ lấy máy từ đơn giữ chỗ 0đ", false, "0903334444", null, "Trần Sale Mới", "Chủ xe Lô 0đ",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                    deductStock: false, sellerRecordId: seller2Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: false);
                var cskhZeroBatchLineId = v7Orders.List().First(o => o.Id == cskhOrdFromZeroBatch).Lines[0].Id;
                v7Orders.ReportLines(cskhUserId, cskhOrdFromZeroBatch, [new V7OrderLineReport(cskhZeroBatchLineId, zeroHeldImei, "51H-099.99", "Xe lắp từ lô 0đ")]);
                v7Orders.Complete(cskhUserId, cskhOrdFromZeroBatch);
                Assert(db.Devices().Any(d => d.Imei == zeroHeldImei && d.Plate == "51H-099.99") &&
                       db.Products().First(p => p.Id == nasaProdAId).StockInHand == 0,
                    "Với đơn giữ chỗ 0 ₫ của Kế toán, CSKH nhập BSX + IMEI vẫn tiếp nhận và hoàn thành mượt mà.");

                // Kiểm chứng thống kê Seller theo tháng: Không cộng trùng đơn gia hạn GH7 vào Đơn bán mới, không đếm đơn giữ chỗ 0 ₫ (ktZeroHoldOrd) và không cộng bảng kê nợ cũ HD-KH%
                var curSellerYm = DateTime.Today.ToString("yyyy-MM");
                var sellerPeriods = catalog.SellerAvailablePeriods();
                var seller2MonthRow = catalog.Sellers(curSellerYm).First(s => s.Id == seller2Id);
                var seller2Logs = catalog.SellerWorkLogs(seller2Id, curSellerYm);
                var zeroHoldCode = v7Orders.List().First(o => o.Id == ktZeroHoldOrd).Code;
                var completedNewSaleLogs = seller2Logs.Where(l => l.Kind != "Gia hạn thiết bị" && l.Status == VnLabels.OrderStatus("COMPLETED")).ToList();
                Assert(sellerPeriods.Any(p => p.Ym == curSellerYm) &&
                       !seller2Logs.Any(l => l.Code == zeroHoldCode) &&
                       !completedNewSaleLogs.Any(l => l.Code.StartsWith("GH7-", StringComparison.OrdinalIgnoreCase)) &&
                       seller2MonthRow.CompletedOrders >= completedNewSaleLogs.Count &&
                       seller2MonthRow.CompletedDevices >= completedNewSaleLogs.Sum(l => l.DeviceQty),
                    $"Thống kê Seller theo tháng ({curSellerYm}) phải khớp số đơn bán mới ({seller2MonthRow.CompletedOrders}), loại trừ đơn giữ chỗ 0 ₫ ({zeroHoldCode}) và không cộng trùng đơn gia hạn GH7.");

                // F12-C: Kiểm chứng Chốt ERP #2 (Strict Inbound-First khi chọn Trừ tồn kho; chỉ mở khi chọn Không trừ tồn kho & tự đối khớp nếu KT nhập lô sau)
                var cskhTypoOrd = v7Orders.CreateMulti(cskhUserId, cust3Id,
                    [new V7OrderLineDraft(nasaProdAId, 1, CustomUnitPrice: 700_000)],
                    "Quận 7", "Đơn Trừ kho nhưng gõ IMEI chưa nhập kho", false, "0903334444", null, "Trần Sale Mới", "Chủ xe Gõ Nhầm",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Nguyễn Kỹ Thuật", installerEmployeeId: installerId,
                    deductStock: true, sellerRecordId: seller2Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: false);
                var cskhTypoLineId = v7Orders.List().First(o => o.Id == cskhTypoOrd).Lines[0].Id;
                v7Orders.ReportLines(cskhUserId, cskhTypoOrd, [new V7OrderLineReport(cskhTypoLineId, "1200020001", "51H-200.01", "Xe chưa nhập kho")]);
                AssertThrows(() => v7Orders.Complete(cskhUserId, cskhTypoOrd),
                    "Đơn bật Trừ tồn kho phải chặn ngay nếu mã IMEI không tồn tại trong Kho (chống gõ nhầm số IMEI)");
                v7Orders.SoftDeleteOrder(ownerId, cskhTypoOrd);

                // Khi CSKH chủ động tích rõ 'Không trừ tồn kho' (deductStock: false) cho thiết bị ngoài kho, cho phép hoàn thành; nếu sau đó KT nhập lô trùng mã thì vẫn đối khớp êm!
                var cskhFirstOrd = v7Orders.CreateMulti(cskhUserId, cust3Id,
                    [new V7OrderLineDraft(nasaProdAId, 1, CustomUnitPrice: 700_000)],
                    "Quận 7", "Đơn Không trừ kho thiết bị ngoài", false, "0903334444", null, "Trần Sale Mới", "Chủ xe Thiết Bị Ngoài",
                    durationMonths: 12, warehouseId: wh1Id, partner: true, installer: "Hãng tự cấp", installerEmployeeId: null,
                    deductStock: false, sellerRecordId: seller2Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: false);
                var cskhFirstLineId = v7Orders.List().First(o => o.Id == cskhFirstOrd).Lines[0].Id;
                v7Orders.ReportLines(cskhUserId, cskhFirstOrd, [new V7OrderLineReport(cskhFirstLineId, "1200020001", "51H-200.01", "Xe Hãng lắp trước")]);
                v7Orders.Complete(cskhUserId, cskhFirstOrd);
                var cskhFirstCode = v7Orders.List().First(o => o.Id == cskhFirstOrd).Code;
                Assert(db.Devices().Any(d => d.Imei == "1200020001" && d.Plate == "51H-200.01") &&
                       db.Invoices().Any(i => i.RefCode == cskhFirstCode && i.Type == "PURCHASE" && i.Code.StartsWith("LNCC-")),
                    "Đơn Hãng đi lắp Không trừ tồn kho tự động kích hoạt thiết bị & treo chứng từ LNCC- ngay khi hoàn thành.");

                db.ActorId = keToanUserId;
                db.Receive(nasaProdAId, wh1Id, "1200020001\n1200020002\n1200020003", supplierId: supplierId, unitCostOverride: 500_000);
                db.ActorId = ownerId;
                var cskhFirstAfterKtReceive = v7Orders.List().First(o => o.Id == cskhFirstOrd);
                Assert(cskhFirstAfterKtReceive.DeductStock &&
                       !db.Invoices().Any(i => i.RefCode == cskhFirstCode && i.Type == "PURCHASE") &&
                       db.Devices().Any(d => d.Imei == "1200020001" && d.Plate == "51H-200.01") &&
                       db.Products().First(p => p.Id == nasaProdAId).StockInHand == 2,
                    "Kế toán nhập lô 3 IMEI sau đó vẫn lưu mượt, tự động thu hồi LNCC- lẻ tránh tính trùng công nợ 2 lần và đối khớp chuẩn 2 máy còn lại vào IN_STOCK.");

                // Dọn các đơn test F12 để giữ nguyên số lượng Active chuẩn cho bước kiểm toán kế tiếp
                v7Orders.SoftDeleteOrder(ownerId, cskhFirstOrd);
                v7Orders.SoftDeleteOrder(ownerId, cskhOrdFromZeroBatch);
                v7Orders.SoftDeleteOrder(ownerId, ktZeroHoldOrd);
                v7Orders.SoftDeleteOrder(ownerId, ktPaidBatchOrd);
                v7Orders.SoftDeleteOrder(ownerId, cskhOrd2);
                v7Orders.SoftDeleteOrder(ownerId, cskhOrd1);
                Assert(db.Products().First(p => p.Id == nasaProdAId).StockInHand == sp19BaseStock + 6,
                    $"Sau khi xóa mềm toàn bộ đơn test F12, cả 6 máy mới nhập (3 lô A + 3 lô C) phải hoàn trả đầy đủ về IN_STOCK (thực tế: {db.Products().First(p => p.Id == nasaProdAId).StockInHand}).");

                // F13. Kiểm chứng trọn vẹn luồng Đơn Ký Gửi (KG7) chuẩn ERP:
                // Giao 10 thiết bị ký gửi -> Lắp 4 thiết bị (ghi nhận công nợ đúng 4 TB) -> Trả lại 1 TB về kho (0 ₫ công nợ) -> CSKH lập SO7 lẻ lấy 1 TB từ mục Ký gửi -> Thu hồi nốt 4 TB còn lại -> KG7 tự động hoàn thành!
                db.Receive(nasaProdAId, wh1Id, "1200030001\n1200030002\n1200030003", supplierId: supplierId, unitCostOverride: 500_000);
                var stockBeforeKg = db.Products().First(p => p.Id == nasaProdAId).StockInHand; // = 10
                Assert(stockBeforeKg == 10, $"Chuẩn bị đủ 10 thiết bị trong Kho trước khi tạo Đơn ký gửi (thực tế: {stockBeforeKg}).");

                var (kgOrdId, kgOrdCode, kgCnt) = v7Orders.CreateConsignmentOrder(
                    actor: keToanUserId,
                    holderType: "SUPPLIER",
                    customerId: cust3Id,
                    technicianEmployeeId: null,
                    supplierId: supplierId,
                    partnerHolderName: null,
                    warehouseId: wh1Id,
                    items: [new V7OrderLineDraft(nasaProdAId, 10, CustomUnitPrice: 1_000_000)],
                    address: "Kho Đối tác Tỉnh",
                    notes: "Xuất ký gửi lô 10 thiết bị GPS",
                    sellerRecordId: seller2Id);

                var sumAfterKg = db.ProductStockSummaries().First(s => s.ProductId == nasaProdAId);
                var kgDetailRows = db.ProductImeiDetails(nasaProdAId).Where(d => d.OrderCode == kgOrdCode).ToList();
                var kgCreatedOrd = v7Orders.List().First(o => o.Id == kgOrdId);
                var kgActiveChoices = v7Orders.GetActiveConsignedStockChoices().Where(c => c.ConsignmentOrderId == kgOrdId).ToList();
                Assert(kgOrdCode.StartsWith("KG7-") && kgCnt == 10 &&
                       sumAfterKg.InStockQty == 0 && sumAfterKg.ConsignedOrTechQty == 10 &&
                       kgDetailRows.Count == 10 && kgDetailRows.All(d => d.Holder.StartsWith("NCC:")) &&
                       string.IsNullOrEmpty(kgCreatedOrd.Imei) &&
                       kgCreatedOrd.Lines.All(l => string.IsNullOrEmpty(l.Imei)) &&
                       kgActiveChoices.All(c => string.IsNullOrEmpty(c.Imei)) &&
                       !db.Invoices().Any(i => i.RefCode == kgOrdCode),
                    $"Sau khi tạo Đơn ký gửi {kgOrdCode} (10 TB): Không gắn sẵn IMEI lên dòng HELD, Tồn khả dụng = {sumAfterKg.InStockQty}, Ký gửi = {sumAfterKg.ConsignedOrTechQty}, Công nợ = 0 ₫.");

                // Đợt 1: Lắp 4 thiết bị (2 xe nhập IMEI ngay + 2 xe để trống hoàn thành trước, bổ sung IMEI sau giống Đơn lắp đặt SO7)
                var kgLines = kgCreatedOrd.Lines;
                var batch1Drafts = new List<V7ConsignmentConsumeDraft>
                {
                    new(kgLines[0].Id, 1, "1200030001", "60H-400.01", "Xe Ký gửi 1", 1_000_000),
                    new(kgLines[1].Id, 1, "1200030002", "60H-400.02", "Xe Ký gửi 2", 1_000_000),
                    new(kgLines[2].Id, 1, "", "60H-400.03", "Xe Ký gửi 3 (Bổ sung IMEI sau)", 1_000_000),
                    new(kgLines[3].Id, 1, "", "60H-400.04", "Xe Ký gửi 4 (Bổ sung IMEI sau)", 1_000_000)
                };
                var batch1Res = v7Orders.ConsumeConsignmentBatch(
                    actor: cskhUserId,
                    consignmentOrderId: kgOrdId,
                    consumeItems: batch1Drafts,
                    targetCustomerId: cust3Id,
                    consumeOrderKind: "INSTALL",
                    sellerRecordId: seller2Id,
                    notes: "Báo lắp đợt 1 gồm 4 xe (2 có IMEI + 2 bổ sung sau)");

                var childBatch1BeforeSup = v7Orders.List().First(o => o.Id == batch1Res.ChildOrderId);
                var sumAfterBatch1 = db.ProductStockSummaries().First(s => s.ProductId == nasaProdAId);
                var batch1Inv = db.Invoices().First(i => i.RefCode == batch1Res.ChildOrderCode && i.Type == "SALE");
                var kgAfterBatch1 = v7Orders.List().First(o => o.Id == kgOrdId);
                Assert(batch1Res.ConsumedCount == 4 && batch1Res.RemainingHeldCount == 6 &&
                       batch1Inv.Total == 4_000_000 &&
                       childBatch1BeforeSup.HasMissingImei && childBatch1BeforeSup.MissingImeiCount == 2 &&
                       sumAfterBatch1.InStockQty == 0 && sumAfterBatch1.ConsignedOrTechQty == 6 &&
                       kgAfterBatch1.Status != "COMPLETED" && kgAfterBatch1.ConsignmentInstalledQty == 4 && kgAfterBatch1.ConsignmentHeldQty == 6 &&
                       kgAfterBatch1.Lines.Where(l => l.ConsignmentLineStatus == "HELD").All(l => string.IsNullOrEmpty(l.Imei)) &&
                       db.Devices().Any(d => d.Plate == "60H-400.01" && d.Imei == "1200030001"),
                    $"Sau khi lắp 4 TB (2 chờ nhập IMEI): Đơn con {batch1Res.ChildOrderCode} ở trạng thái Chờ nhập 2 IMEI, Hóa đơn công nợ = {batch1Inv.Total:N0} ₫, Ký gửi còn 6 ({sumAfterBatch1.ConsignedOrTechQty}), Tồn kho vẫn 0 ({sumAfterBatch1.InStockQty}).");

                // Bổ sung IMEI sau cho 2 dòng chờ nhập trên đơn con SO7 (trong đó 1200030003 & 1200020003 đang nằm trong suất giữ ẩn danh của KG7) -> Hoán đổi suất êm, không hụt 6 dòng HELD của KG7!
                var supPayload = childBatch1BeforeSup.Lines.Select((ln, idx) =>
                    new V7OrderLineReport(
                        ln.Id,
                        idx == 2 ? "1200030003" : idx == 3 ? "1200020003" : (ln.Imei ?? ""),
                        ln.PlateNo,
                        ln.VinNo)).ToList();
                var newlySupCnt = v7Orders.SupplementCompletedOrderImeis(cskhUserId, batch1Res.ChildOrderId, supPayload);
                var childBatch1AfterSup = v7Orders.List().First(o => o.Id == batch1Res.ChildOrderId);
                var sumAfterSup = db.ProductStockSummaries().First(s => s.ProductId == nasaProdAId);
                var kgAfterSup = v7Orders.List().First(o => o.Id == kgOrdId);
                Assert(newlySupCnt == 2 && !childBatch1AfterSup.HasMissingImei &&
                       sumAfterSup.InStockQty == 0 && sumAfterSup.ConsignedOrTechQty == 6 &&
                       kgAfterSup.ConsignmentInstalledQty == 4 && kgAfterSup.ConsignmentHeldQty == 6 &&
                       kgAfterSup.Lines.Where(l => l.ConsignmentLineStatus == "INSTALLED").All(l => !string.IsNullOrEmpty(l.Imei)) &&
                       kgAfterSup.Lines.Where(l => l.ConsignmentLineStatus == "HELD").All(l => string.IsNullOrEmpty(l.Imei)) &&
                       db.Devices().Any(d => d.Plate == "60H-400.03" && d.Imei == "1200030003") &&
                       db.Devices().Any(d => d.Plate == "60H-400.04" && d.Imei == "1200020003"),
                    "Sau khi bổ sung 2 IMEI trên đơn con: Kích hoạt đủ 4 xe, đồng bộ IMEI ngược về 4 dòng Đã lắp của KG7, giữ nguyên 6 dòng Đang ký gửi (không trừ trùng tồn kho).");

                // Đợt 2: Khách trả lại 1 thiết bị về kho -> Tồn kho tăng +1, Ký gửi giảm còn 5, Công nợ vẫn giữ nguyên 4.000.000 ₫ (0 ₫ phát sinh)
                var return1Line = v7Orders.List().First(o => o.Id == kgOrdId).Lines.First(l => l.ConsignmentLineStatus == "HELD");
                var ret1Res = v7Orders.ReturnConsignmentLines(ownerId, kgOrdId, [(return1Line.Id, 1)], wh1Id, "Khách trả lại 1 máy");
                var sumAfterRet1 = db.ProductStockSummaries().First(s => s.ProductId == nasaProdAId);
                var kgAfterRet1 = v7Orders.List().First(o => o.Id == kgOrdId);
                Assert(ret1Res.ReturnedCount == 1 && ret1Res.RemainingHeldCount == 5 &&
                       sumAfterRet1.InStockQty == 1 && sumAfterRet1.ConsignedOrTechQty == 5 &&
                       kgAfterRet1.ConsignmentInstalledQty == 4 && kgAfterRet1.ConsignmentReturnedQty == 1 && kgAfterRet1.ConsignmentHeldQty == 5 &&
                       db.Invoices().First(i => i.RefCode == batch1Res.ChildOrderCode && i.Type == "SALE").Total == 4_000_000,
                    $"Sau khi trả lại 1 TB: Tồn kho khả dụng tăng về 1 ({sumAfterRet1.InStockQty}), Ký gửi còn 5 ({sumAfterRet1.ConsignedOrTechQty}), Công nợ không bị biến động.");

                // Kiểm chứng hoán đổi tự động ReclaimAnonymouslyHeldStockUnitIfNeeded:
                // Khi đơn lắp đặt kho thường (không liên quan KG7) lắp trúng 1 mã IMEI thật đang bị KG7 giữ suất ẩn danh trong lúc IN_STOCK = 1 -> tự đổi suất KG7 sang máy IN_STOCK để giữ nguyên Ký gửi = 5!
                var anonHeldDetail = db.ProductImeiDetails(nasaProdAId).First(d => d.Status == "CONSIGNED" && !d.Imei.StartsWith("KHO-"));
                var unrelatedWhOrd = v7Orders.CreateMulti(
                    cskhUserId, cust2Id,
                    [new V7OrderLineDraft(nasaProdAId, 1, CustomUnitPrice: 1_100_000, Imei: anonHeldDetail.Imei, PlateNo: "51H-888.77", VinNo: "Xe kho thường")],
                    "Q1", "Đơn kho thường trùng suất ẩn danh KG7", false, "0901112222", null, "Sale Nội Bộ", "Chủ xe Q1",
                    durationMonths: 12, warehouseId: wh1Id, partner: false, installer: "Kỹ thuật TNM", installerEmployeeId: installerId,
                    deductStock: true, sellerRecordId: seller2Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: true);
                var sumAfterUnrelated = db.ProductStockSummaries().First(s => s.ProductId == nasaProdAId);
                Assert(sumAfterUnrelated.InStockQty == 0 && sumAfterUnrelated.ConsignedOrTechQty == 5,
                    $"Đơn lắp đặt ngoài KG7 dùng hộp IMEI {anonHeldDetail.Imei} phải tự hoán đổi suất giữ ẩn danh, giữ nguyên Ký gửi = 5 (thực tế: {sumAfterUnrelated.ConsignedOrTechQty}), Tồn kho = 0.");
                v7Orders.SoftDeleteOrder(ownerId, unrelatedWhOrd);

                // Đợt 3: CSKH tạo đơn TM7 lẻ liên kết nguồn Ký gửi (chưa điền IMEI lúc tạo) -> Tự động trừ từ Ký gửi (5 -> 4), không đụng vào 1 máy IN_STOCK!
                var consignedChoice = v7Orders.GetActiveConsignedStockChoices().First(c => c.ConsignmentOrderId == kgOrdId);
                var cskhDirectFromKg = v7Orders.CreateMulti(
                    cskhUserId, cust3Id,
                    [new V7OrderLineDraft(consignedChoice.ProductId, 1, CustomUnitPrice: 1_000_000, Imei: consignedChoice.Imei, PlateNo: "60H-400.99", VinNo: "Xe CSKH lấy từ KG", ReservedStockUnitId: consignedChoice.StockUnitId)],
                    "Đồng Nai", "CSKH báo đơn lẻ từ nguồn ký gửi", false, "0903334444", null, "Trần Sale Mới", "Chủ xe lẻ KG",
                    durationMonths: 12, warehouseId: wh1Id, partner: true, installer: "NCC lắp", installerEmployeeId: null,
                    deductStock: true, sellerRecordId: seller2Id, noInstallFee: true, orderKind: "COMMERCIAL",
                    completeImmediately: true, parentConsignmentOrderId: kgOrdId);
                var sumAfterDirect = db.ProductStockSummaries().First(s => s.ProductId == nasaProdAId);
                var kgAfterDirect = v7Orders.List().First(o => o.Id == kgOrdId);
                Assert(sumAfterDirect.InStockQty == 1 && sumAfterDirect.ConsignedOrTechQty == 4 &&
                       kgAfterDirect.ConsignmentInstalledQty == 5 && kgAfterDirect.ConsignmentHeldQty == 4,
                    $"CSKH tạo đơn lẻ lấy máy ký gửi phải trừ từ cột Ký gửi (còn {sumAfterDirect.ConsignedOrTechQty}), giữ nguyên Tồn kho khả dụng = {sumAfterDirect.InStockQty}.");

                // Đợt 4: Thu hồi nốt 4 thiết bị còn lại về kho -> Còn giữ = 0 -> Đơn ký gửi KG7 tự động chuyển sang COMPLETED!
                var remHeldLines = kgAfterDirect.Lines.Where(l => l.ConsignmentLineStatus == "HELD").Select(l => (l.Id, l.Quantity)).ToList();
                var retRestRes = v7Orders.ReturnConsignmentLines(ownerId, kgOrdId, remHeldLines, wh1Id, "Thu hồi nốt cuối kỳ");
                var kgCompleted = v7Orders.List().First(o => o.Id == kgOrdId);
                Assert(retRestRes.RemainingHeldCount == 0 && kgCompleted.Status == "COMPLETED" &&
                       kgCompleted.ConsignmentInstalledQty == 5 && kgCompleted.ConsignmentReturnedQty == 5 && kgCompleted.ConsignmentHeldQty == 0,
                    $"Khi đã lắp 5 + trả kho 5 = 10/10, Đơn ký gửi {kgOrdCode} phải tự động chuyển sang COMPLETED (thực tế: {kgCompleted.Status}).");

                // Dọn các đơn test F13 để giữ nguyên số lượng Active chuẩn cho bước kiểm toán kế tiếp
                v7Orders.SoftDeleteOrder(ownerId, cskhDirectFromKg);
                v7Orders.SoftDeleteOrder(ownerId, batch1Res.ChildOrderId);
                v7Orders.SoftDeleteOrder(ownerId, kgOrdId);
                Assert(db.Products().First(p => p.Id == nasaProdAId).StockInHand == 10 &&
                       db.ProductStockSummaries().First(s => s.ProductId == nasaProdAId).ConsignedOrTechQty == 0,
                    "Sau khi dọn đơn test F13, toàn bộ 10 thiết bị hoàn về IN_STOCK và cột Ký gửi = 0.");

                // F13b. Kiểm chứng Đơn Ký Gửi (KG7) với sản phẩm Số lượng không IMEI (như Camera CM035) khi kho đang chọn trên giao diện = 0 nhưng kho gốc có đủ 3 cái:
                var whEmptyId = catalog.SaveWarehouse(ownerId, null, "KHO-EMPTY", "A Kho Phụ Chưa Có Hàng", areaId, "Q1");
                var qtyBeforeKg = db.Products().First(p => p.Id == qtyProdId).StockInHand; // >= 37
                var (kgQtyOrdId, kgQtyCode, kgQtyCnt) = v7Orders.CreateConsignmentOrder(
                    actor: keToanUserId,
                    holderType: "TECHNICIAN",
                    customerId: null,
                    technicianEmployeeId: installerId,
                    supplierId: null,
                    partnerHolderName: null,
                    warehouseId: whEmptyId,
                    items: [new V7OrderLineDraft(qtyProdId, 3, CustomUnitPrice: 550_000)],
                    notes: "Ký gửi 3 Camera không IMEI (kho chọn = 0, tự rút từ kho có tồn)");
                var qtySumAfterKg = db.ProductStockSummaries().First(s => s.ProductId == qtyProdId);
                Assert(kgQtyCnt == 3 && qtySumAfterKg.InStockQty == qtyBeforeKg - 3 && qtySumAfterKg.ConsignedOrTechQty == 3,
                    $"Ký gửi 3 SP không IMEI phải tự rút liên kho chuẩn xác: Tồn giảm 3 ({qtySumAfterKg.InStockQty}), Ký gửi = {qtySumAfterKg.ConsignedOrTechQty}.");
                var kgQtyLine = v7Orders.List().First(o => o.Id == kgQtyOrdId).Lines[0];
                var kgQtyBatch = v7Orders.ConsumeConsignmentBatch(
                    cskhUserId, kgQtyOrdId, [new V7ConsignmentConsumeDraft(kgQtyLine.Id, 2, "", "51H-035.01", "Xe lắp 2 Cam", 550_000)],
                    targetCustomerId: cust3Id, consumeOrderKind: "COMMERCIAL", sellerRecordId: seller2Id);
                Assert(kgQtyBatch.ConsumedCount == 2 && kgQtyBatch.RemainingHeldCount == 1 &&
                       db.ProductStockSummaries().First(s => s.ProductId == qtyProdId).ConsignedOrTechQty == 1,
                    "Sau khi nghiệm thu 2/3 Camera ký gửi, cột Ký gửi còn đúng 1.");
                v7Orders.SoftDeleteOrder(ownerId, kgQtyBatch.ChildOrderId);
                v7Orders.SoftDeleteOrder(ownerId, kgQtyOrdId);
                Assert(db.Products().First(p => p.Id == qtyProdId).StockInHand == qtyBeforeKg &&
                       db.ProductStockSummaries().First(s => s.ProductId == qtyProdId).ConsignedOrTechQty == 0,
                    "Sau khi xóa mềm đơn nghiệm thu con & đơn KG7 hàng số lượng, tồn kho khôi phục 100% không lệch.");

                // F14. Kiểm chứng luồng Giá gia hạn trả NCC & Tự động treo Công nợ Phải trả NCC (GNCC) + Chốt chặn an toàn T10 (< 2026-11-01):
                var f14ProdSku = productMaster.Save(ownerId, new ProductMaster.ProductDraft(null, prodGroupId, "Định vị F14 Test GH NCC", "GOODS", "Bộ", true, 12, CustomSku: "SPF14GH"));
                var f14ProdId = productMaster.Products().First(p => p.Sku == f14ProdSku).Id;
                catalog.SetSupplierGroupPrice(ownerId, supGroupId, f14ProdId, 500_000, DateTime.Today, renewalCost: 0);
                var f14BaseOrdId = v7Orders.CreateMulti(
                    cskhUserId, cust3Id,
                    [new V7OrderLineDraft(f14ProdId, 1, CustomUnitPrice: 1_000_000, Imei: "1200091401", PlateNo: "60H-914.01", VinNo: "Xe Test Gia Hạn NCC")],
                    "Đồng Nai", "Đơn gốc F14", false, "0903334444", null, "Trần Sale Mới", "Chủ xe F14",
                    durationMonths: 12, warehouseId: wh1Id, partner: true, installer: "NCC lắp", installerEmployeeId: null,
                    deductStock: false, sellerRecordId: seller2Id, noInstallFee: true, orderKind: "COMMERCIAL", completeImmediately: true);
                var f14ActId = db.Devices().First(d => d.Plate == "60H-914.01").ActivationId;

                // 1) Lập 1 đơn gia hạn kỳ T10 (2026-10-20) và 1 đơn gia hạn kỳ T11 (2026-11-15) khi NCC chưa nhập Giá gia hạn (= 0 ₫)
                var (f14OctOrdId, f14OctCode, _, _) = v7Orders.CreateRenewalOrder(
                    cskhUserId, null, [new V7RenewalLineDraft(f14ActId, CustomPriceVnd: 960_000)],
                    durationMonths: 12, renewedDate: "2026-10-20", sellerRecordId: seller2Id, notes: "GH kỳ T10 (trước mốc khóa)");
                var (f14NovOrdId, f14NovCode, _, _) = v7Orders.CreateRenewalOrder(
                    cskhUserId, null, [new V7RenewalLineDraft(f14ActId, CustomPriceVnd: 960_000)],
                    durationMonths: 12, renewedDate: "2026-11-15", sellerRecordId: seller2Id, notes: "GH kỳ T11 chờ nhập số NCC");
                Assert(db.Invoices().Any(i => i.RefCode == f14NovCode && i.Type == "RENEWAL" && i.Total == 960_000) &&
                       !db.Invoices().Any(i => i.RefCode == f14NovCode && i.Type == "PURCHASE"),
                    "Khi chưa khai báo Giá gia hạn NCC (= 0 ₫), đơn T11 chỉ tạo hóa đơn phải thu KH, chưa tạo GNCC.");

                // 2) Nhân sự nhập tay Giá gia hạn trả NCC = 420.000 ₫ vào Bảng giá nhóm NCC & kích hoạt đồng bộ tự động
                catalog.SetSupplierGroupPrice(ownerId, supGroupId, f14ProdId, 500_000, DateTime.Today, renewalCost: 420_000);
                var (f14SyncedCnt, f14CreatedCnt) = db.SyncHistoricalRenewalSupplierDebt(supGroupId, keToanUserId);
                var f14NovSupInv = db.Invoices().FirstOrDefault(i => i.RefCode == f14NovCode && i.Type == "PURCHASE");
                Assert(f14CreatedCnt >= 1 && f14NovSupInv is not null && f14NovSupInv.Code.StartsWith("GNCC-") && f14NovSupInv.Total == 420_000 &&
                       !db.Invoices().Any(i => i.RefCode == f14OctCode && i.Type == "PURCHASE"),
                    $"Sau khi nhập Giá gia hạn NCC 420k: Đơn T11 phải tự sinh GNCC 420.000 ₫ (thực tế: {f14NovSupInv?.Total ?? 0:N0}), còn đơn T10 phải bị chặn tuyệt đối không đẩy lùi công nợ.");

                // 3) Tạo mới 1 Đơn gia hạn phát sinh mới hôm nay -> Tự động treo song song cả Phải thu KH (960k) lẫn Phải trả NCC (420k), cho phép sửa giá NCC sang 450k
                var (f14NewOrdId, f14NewCode, _, _) = v7Orders.CreateRenewalOrder(
                    cskhUserId, null, [new V7RenewalLineDraft(f14ActId, CustomPriceVnd: 960_000)],
                    durationMonths: 12, renewedDate: "2026-12-04", sellerRecordId: seller2Id, notes: "GH phát sinh mới T12");
                var f14NewSupInv = db.Invoices().FirstOrDefault(i => i.RefCode == f14NewCode && i.Type == "PURCHASE");
                Assert(f14NewSupInv is not null && f14NewSupInv.Total == 420_000,
                    $"Đơn gia hạn phát sinh mới phải tự động treo ngay công nợ NCC 420.000 ₫ ({f14NewSupInv?.Code}).");

                var f14Line = v7Orders.List().First(o => o.Id == f14NewOrdId).Lines[0];
                v7Orders.UpdateRenewalOrder(
                    keToanUserId, f14NewOrdId, "2026-12-04", seller2Id, null, "Cập nhật giá GH NCC",
                    [new V7RenewalOrderLineUpdate(f14Line.Id, f14Line.PrevExpiry, f14Line.NewExpiry, 960_000, f14Line.PlateNo, f14Line.VinNo, CustomCostVnd: 450_000, IsCustomCost: true)]);
                Assert(db.Invoices().First(i => i.RefCode == f14NewCode && i.Type == "PURCHASE").Total == 450_000,
                    "Khi sửa Giá trả NCC trên Đơn gia hạn chưa chốt số, chứng từ GNCC bên Kế toán phải cập nhật đồng bộ sang 450.000 ₫.");

                // 4) Khi đổi Bảng giá NCC sang mức mới (490k): đơn tiêu chuẩn (f14NovCode) tự cập nhật 490k, NHƯNG đơn đã chỉnh tay riêng (f14NewCode = 450k) PHẢI ĐƯỢC BẢO VỆ SNAPSHOT KHÔNG BỊ GHI ĐÈ!
                catalog.SetSupplierGroupPrice(ownerId, supGroupId, f14ProdId, 500_000, DateTime.Today, renewalCost: 490_000);
                db.SyncHistoricalRenewalSupplierDebt(supGroupId, keToanUserId);
                Assert(db.Invoices().First(i => i.RefCode == f14NewCode && i.Type == "PURCHASE").Total == 450_000 &&
                       db.Invoices().First(i => i.RefCode == f14NovCode && i.Type == "PURCHASE").Total == 490_000,
                    "Đơn gia hạn đã chỉnh tay Giá NCC riêng (450k) phải được khóa bảo vệ Snapshot, tuyệt đối không bị ghi đè khi đổi Bảng giá NCC!");

                // Dọn sạch các đơn test F14 trước khi chạy đối soát cuối bước
                v7Orders.SoftDeleteOrder(ownerId, f14NewOrdId);
                v7Orders.SoftDeleteOrder(ownerId, f14NovOrdId);
                v7Orders.SoftDeleteOrder(ownerId, f14OctOrdId);
                v7Orders.SoftDeleteOrder(ownerId, f14BaseOrdId);
                Assert(!db.Invoices().Any(i => i.RefCode == f14NewCode || i.RefCode == f14NovCode) &&
                       db.Products().First(p => p.Id == nasaProdAId).StockInHand == 10,
                    "Sau khi xóa mềm đơn gia hạn F14, cả chứng từ RENEWAL lẫn GNCC phải được hủy sạch và tồn kho giữ nguyên 10.");

                // F15. Kiểm chứng phân quyền Điều chỉnh đơn đã hoàn thành (Kế toán / Owner / Main / Role chỉ định) & đồng bộ Công nợ + Ngày hết hạn Thiết bị:
                Assert(auth.AllowedPermissions(ownerId).Contains(Permissions.OrdersAdjustCompleted)
                       && auth.AllowedPermissions(keToanUserId).Contains(Permissions.OrdersAdjustCompleted)
                       && !auth.AllowedPermissions(staffUserId).Contains(Permissions.OrdersAdjustCompleted)
                       && !auth.AllowedPermissions(cskhUserId).Contains(Permissions.OrdersAdjustCompleted),
                    "Mặc định chỉ Owner/Admin/Main và Kế toán có quyền OrdersAdjustCompleted; CSKH và Kho không có quyền này.");
                Assert(v7Orders.CanAdjustCompletedOrderActor(ownerId)
                       && v7Orders.CanAdjustCompletedOrderActor(keToanUserId)
                       && !v7Orders.CanAdjustCompletedOrderActor(staffUserId)
                       && !v7Orders.CanAdjustCompletedOrderActor(cskhUserId),
                    "Backend CanAdjustCompletedOrderActor phải khớp 100% với phân quyền RBAC.");

                var f15OrdId = v7Orders.CreateMulti(
                    cskhUserId, cust3Id,
                    [new V7OrderLineDraft(f14ProdId, 1, CustomUnitPrice: 1_450_000, Imei: "1200091501", PlateNo: "60H-915.01", VinNo: "Xe Test Điều Chỉnh Đơn HT")],
                    "Biên Hòa", "Đơn lắp đặt F15 test điều chỉnh", false, "0903335555", null, "Trần Sale Mới", "Chủ xe F15",
                    durationMonths: 12, warehouseId: wh1Id, partner: true, installer: "NCC lắp", installerEmployeeId: null,
                    deductStock: false, sellerRecordId: seller2Id, noInstallFee: false, orderKind: "INSTALL", completeImmediately: true, activatedDate: "2026-12-05");
                var f15OrdLoaded = v7Orders.List().First(o => o.Id == f15OrdId);
                var f15Line = f15OrdLoaded.Lines[0];
                var f15ActId = db.Devices().First(d => d.Imei == "1200091501").ActivationId;
                var f15PartnerPurInv = db.Invoices().FirstOrDefault(i => i.RefCode == f15OrdLoaded.Code && i.Type == "PURCHASE");
                Assert(f15PartnerPurInv is not null && f15PartnerPurInv.Code.StartsWith("LNCC-") && f15PartnerPurInv.Total == 500_000,
                    $"Đơn SO7 chọn chế độ Hãng / NCC đi lắp (Không trừ tồn kho) phải tự động treo chứng từ Phải trả NCC LNCC-... 500.000 ₫ ngay khi hoàn thành (thực tế: {f15PartnerPurInv?.Code} = {f15PartnerPurInv?.Total ?? 0:N0}).");
                db.ActorId = keToanUserId;
                db.SetInvoiceLock(f15PartnerPurInv!.Id, true);
                AssertThrows(() => db.Receive(f14ProdId, wh1Id, "1200091501", supplierId),
                    "Chặn nhập kho trùng IMEI khi chứng từ LNCC- trên đơn Hãng lắp đã khóa sổ hoặc thanh toán");
                db.SetInvoiceLock(f15PartnerPurInv.Id, false);
                db.ActorId = ownerId;

                // 1) CSKH & Thủ kho bị chặn điều chỉnh đơn SO7 đã hoàn thành
                AssertThrows(() => v7Orders.UpdateCompletedOrderMain(
                    cskhUserId, f15OrdId, cust3Id, "Chủ xe F15", "0903335555", "Biên Hòa", "", 12, "CSKH cố sửa giá", false,
                    wh1Id, true, "NCC lắp", null, false, false, seller2Id, "Trần Sale Mới",
                    "2026-12-05", [new V7OrderLineEdit(f15Line.Id, 1_100_000, f15Line.Imei ?? "", f15Line.PlateNo, f15Line.VinNo)],
                    customExpiresDate: "2028-12-05", forceSyncDeviceExpiry: true),
                    "Chặn CSKH chưa được cấp quyền điều chỉnh đơn lắp đặt đã hoàn thành");

                // 2) Thử cấp quyền OrdersAdjustCompleted cho Role chỉ định (CSKH) qua SaveRolePermissions rồi thu hồi lại -> hiệu lực tức thì
                var origCskhPermsF15 = auth.RolePermissions(cskhRoleId).ToList();
                var grantedCskhPermsF15 = origCskhPermsF15.Append(Permissions.OrdersAdjustCompleted).Distinct().ToList();
                auth.SaveRolePermissions(ownerId, cskhRoleId, grantedCskhPermsF15);
                Assert(v7Orders.CanAdjustCompletedOrderActor(cskhUserId) && db.CanAdjustCompletedOrderUser(cskhUserId),
                    "Khi Owner cấp quyền OrdersAdjustCompleted cho một Role chỉ định, tài khoản thuộc Role đó được phép ngay.");
                auth.SaveRolePermissions(ownerId, cskhRoleId, origCskhPermsF15);
                Assert(!v7Orders.CanAdjustCompletedOrderActor(cskhUserId) && !db.CanAdjustCompletedOrderUser(cskhUserId),
                    "Khi thu hồi quyền OrdersAdjustCompleted khỏi Role, tài khoản bị khóa quyền điều chỉnh đơn hoàn thành ngay.");

                // 3) Kế toán (keToanUserId) điều chỉnh giá bán + giá vốn trả NCC + ngày hết hạn thiết bị trên đơn SO7 hoàn thành -> đồng bộ Đơn hàng + Công nợ SALE + Công nợ LNCC + Ngày hết hạn TB + Audit Log
                v7Orders.UpdateCompletedOrderMain(
                    keToanUserId, f15OrdId, cust3Id, "Chủ xe F15", "0903335555", "Biên Hòa", "", 24, "Kế toán điều chỉnh giá & hạn 2 năm", false,
                    wh1Id, true, "NCC lắp", null, false, false, seller2Id, "Trần Sale Mới",
                    "2026-12-05", [new V7OrderLineEdit(f15Line.Id, 1_280_000, f15Line.Imei ?? "", f15Line.PlateNo, f15Line.VinNo, CustomCostVnd: 540_000, SupplierId: supplierId, IsCustomCost: true)],
                    customExpiresDate: "2028-10-20", forceSyncDeviceExpiry: true, recordSupplierDebt: true);

                var f15OrdAfterAcc = v7Orders.List().First(o => o.Id == f15OrdId);
                var f15SaleInv = db.Invoices().First(i => i.RefCode == f15OrdLoaded.Code && i.Type == "SALE");
                var f15PurInvAfterAcc = db.Invoices().First(i => i.RefCode == f15OrdLoaded.Code && i.Type == "PURCHASE");
                var f15DevAfterAcc = db.Devices().First(d => d.Imei == "1200091501");
                Assert(f15OrdAfterAcc.Price == 1_280_000
                       && f15OrdAfterAcc.CostSnapshot == 540_000
                       && f15SaleInv.Total == 1_280_000 && f15SaleInv.Balance == 1_280_000
                       && f15PurInvAfterAcc.Total == 540_000
                       && f15DevAfterAcc.ExpiresAt == "2028-10-20",
                    $"Kế toán điều chỉnh đơn SO7 hoàn thành phải đồng bộ Giá đơn ({f15OrdAfterAcc.Price}), Công nợ SALE ({f15SaleInv.Total}), Công nợ NCC LNCC ({f15PurInvAfterAcc.Total}) và Ngày hết hạn TB ({f15DevAfterAcc.ExpiresAt}).");
                Assert(db.Audits().Any(a => a.Action == "ADJUST_COMPLETED_ORDER"),
                    "Kế toán điều chỉnh đơn hoàn thành phải ghi nhận đầy đủ vào Nhật ký hệ thống (ADJUST_COMPLETED_ORDER).");

                // 4) Bảo vệ trần thanh toán trên đơn SO7 hoàn thành: thu 600.000 ₫ -> chặn Kế toán giảm đơn xuống 500.000 ₫, cho phép chỉnh lên 1.350.000 ₫ (còn nợ 750.000 ₫)
                db.PayInvoice(f15SaleInv.Id, 600_000, "BANK");
                AssertThrows(() => v7Orders.UpdateCompletedOrderMain(
                    keToanUserId, f15OrdId, cust3Id, "Chủ xe F15", "0903335555", "Biên Hòa", "", 24, "Giảm dưới số đã thu", false,
                    wh1Id, true, "NCC lắp", null, false, false, seller2Id, "Trần Sale Mới",
                    "2026-12-05", [new V7OrderLineEdit(f15Line.Id, 500_000, f15Line.Imei ?? "", f15Line.PlateNo, f15Line.VinNo)],
                    customExpiresDate: "2028-10-20", forceSyncDeviceExpiry: true),
                    "Chặn điều chỉnh giảm tổng tiền đơn hoàn thành xuống thấp hơn số đã thu");

                v7Orders.UpdateCompletedOrderMain(
                    keToanUserId, f15OrdId, cust3Id, "Chủ xe F15", "0903335555", "Biên Hòa", "", 24, "Chỉnh lên 1.35M", false,
                    wh1Id, true, "NCC lắp", null, false, false, seller2Id, "Trần Sale Mới",
                    "2026-12-05", [new V7OrderLineEdit(f15Line.Id, 1_350_000, f15Line.Imei ?? "", f15Line.PlateNo, f15Line.VinNo)],
                    customExpiresDate: "2028-11-30", forceSyncDeviceExpiry: true);
                var f15SaleInvAfterRaise = db.Invoices().First(i => i.Id == f15SaleInv.Id);
                Assert(f15SaleInvAfterRaise.Total == 1_350_000 && f15SaleInvAfterRaise.Paid == 600_000 && f15SaleInvAfterRaise.Balance == 750_000 && f15SaleInvAfterRaise.Status == "PARTIAL"
                       && db.Devices().First(d => d.Imei == "1200091501").ExpiresAt == "2028-11-30",
                    "Sau khi Kế toán chỉnh đơn lên 1.350.000 ₫ & hạn 2028-11-30, công nợ còn lại phải đúng 750.000 ₫ (PARTIAL) và hạn TB là 2028-11-30.");

                // 5) Đơn gia hạn GH7 hoàn thành: chặn CSKH chỉnh sửa, cho phép Kế toán điều chỉnh giá thu KH + giá trả NCC + ngày hết hạn TB đồng bộ 100%
                var (f15RenOrdId, f15RenCode, _, _) = v7Orders.CreateRenewalOrder(
                    cskhUserId, null, [new V7RenewalLineDraft(f15ActId, CustomPriceVnd: 900_000, CustomCostVnd: 420_000, SupplierId: supplierId, IsCustomCost: true)],
                    durationMonths: 12, renewedDate: "2026-12-05", sellerRecordId: seller2Id, notes: "GH F15");
                var f15RenLine = v7Orders.List().First(o => o.Id == f15RenOrdId).Lines[0];

                AssertThrows(() => v7Orders.UpdateRenewalOrder(
                    cskhUserId, f15RenOrdId, "2026-12-05", seller2Id, null, "CSKH cố sửa GH7",
                    [new V7RenewalOrderLineUpdate(f15RenLine.Id, f15RenLine.PrevExpiry, "2030-06-30", 750_000, f15RenLine.PlateNo, f15RenLine.VinNo)]),
                    "Chặn CSKH chưa được cấp quyền điều chỉnh Đơn gia hạn GH7 đã hoàn thành");

                v7Orders.UpdateRenewalOrder(
                    keToanUserId, f15RenOrdId, "2026-12-05", seller2Id, null, "Kế toán điều chỉnh giá & hạn GH7",
                    [new V7RenewalOrderLineUpdate(f15RenLine.Id, f15RenLine.PrevExpiry, "2030-06-30", 880_000, f15RenLine.PlateNo, f15RenLine.VinNo, CustomCostVnd: 400_000, SupplierId: supplierId, IsCustomCost: true)],
                    recordSupplierDebt: true);
                Assert(v7Orders.List().First(o => o.Id == f15RenOrdId).Price == 880_000
                       && db.Invoices().First(i => i.RefCode == f15RenCode && i.Type == "RENEWAL").Total == 880_000
                       && db.Invoices().First(i => i.RefCode == f15RenCode && i.Type == "PURCHASE").Total == 400_000
                       && db.Devices().First(d => d.ActivationId == f15ActId).ExpiresAt == "2030-06-30",
                    "Kế toán điều chỉnh Đơn gia hạn GH7 phải đồng bộ Phải thu KH (880k), Phải trả NCC GNCC (400k) và Ngày hết hạn TB (2030-06-30).");

                // Dọn sạch dữ liệu test F15
                v7Orders.SoftDeleteOrder(ownerId, f15RenOrdId);
                v7Orders.SoftDeleteOrder(ownerId, f15OrdId);
                Assert(!db.Invoices().Any(i => i.RefCode == f15OrdLoaded.Code)
                       && db.Products().First(p => p.Id == f14ProdId).StockInHand == 0,
                    "Xóa mềm đơn SO7 Hãng đi lắp không trừ kho phải hủy sạch cả SALE lẫn LNCC- và không đẩy nhầm máy ngoài hãng vào Tồn kho nội bộ.");

                // 6) Kiểm thử Phân quyền & Nghiệp vụ Hủy / Thu hồi Đã thu-chi công nợ (finance.payment.cancel):
                //    - Chặn CSKH / Kho tự ý hủy đã thu-chi; cho phép Kế toán (ACCOUNTANT) & Role được chỉ định thực hiện
                //    - Hỗ trợ cả 3 trường hợp: (a) Hủy cấn trừ trực tiếp offset_vnd (như đơn NK-NCC00003-T10 1.780.000 ₫),
                //      (b) Hủy phiếu thu/chi lập nhầm (VOID_VOUCHER), (c) Đối tác hoàn lại tiền thực tế (PARTNER_REFUND -> giữ phiếu cũ & sinh phiếu đối ứng PT-)
                Assert(db.CanCancelFinancePaymentUser(keToanUserId) && !db.CanCancelFinancePaymentUser(cskhUserId) && !db.CanCancelFinancePaymentUser(staffUserId),
                    "Quyền Hủy / Thu hồi đã thu-chi (finance.payment.cancel) phải mặc định cấp cho ACCOUNTANT và chặn CSKH / WAREHOUSE.");

                db.ActorId = keToanUserId;
                var testSupInvId = db.CreateCustomInvoice("PURCHASE", null, supplierId, "NCC Test Hoàn Tiền", "Đơn nhập thử nghiệm hoàn tiền NCC", null, 1, 64_460_000, "2026-12-20", "2026-10-31 23:59:59");
                using (var offConn = new SqliteConnection($"Data Source={dbPath};Foreign Keys=True"))
                {
                    offConn.Open();
                    AuditRuntime.Attach(offConn);
                    using var offScope = AuditRuntime.As(ownerId);
                    using var offCmd = offConn.CreateCommand();
                    offCmd.CommandText = "UPDATE invoices SET offset_vnd=1780000, status='PARTIAL' WHERE id=$id";
                    offCmd.Parameters.AddWithValue("$id", testSupInvId);
                    offCmd.ExecuteNonQuery();
                }

                var invBeforeCancel = db.Invoices().First(i => i.Id == testSupInvId);
                Assert(invBeforeCancel.Paid == 1_780_000 && invBeforeCancel.OffsetVnd == 1_780_000 && invBeforeCancel.Balance == 62_680_000,
                    $"Trạng thái ban đầu đơn cấn trừ 1.780.000 ₫ không khớp: Paid={invBeforeCancel.Paid}, Bal={invBeforeCancel.Balance}");

                AssertThrows(() => db.CancelInvoiceDirectOffsetOrSettle(testSupInvId, "CSKH cố hủy cấn trừ", cskhUserId),
                    "Chặn CSKH chưa được cấp quyền finance.payment.cancel hủy khoản cấn trừ 1.780.000 ₫");

                db.CancelInvoiceDirectOffsetOrSettle(testSupInvId, "NCC hoàn lại tiền thu hộ 1.780.000 ₫", keToanUserId);
                var invAfterOffsetCancel = db.Invoices().First(i => i.Id == testSupInvId);
                Assert(invAfterOffsetCancel.Paid == 0 && invAfterOffsetCancel.OffsetVnd == 0 && invAfterOffsetCancel.Balance == 64_460_000 && invAfterOffsetCancel.Status == "OPEN",
                    $"Sau khi Kế toán hủy cấn trừ 1.780.000 ₫, Đã thu/chi phải về 0 ₫ và Còn nợ khôi phục 64.460.000 ₫ (thực tế: Paid={invAfterOffsetCancel.Paid}, Bal={invAfterOffsetCancel.Balance}, St={invAfterOffsetCancel.Status}).");

                // (b) Hủy phiếu chi lập nhầm (VOID_VOUCHER)
                db.PayInvoice(testSupInvId, 2_000_000, "BANK");
                var itemVoid = db.GetInvoiceSettlementItems(testSupInvId).First(x => x.ItemKind == "ALLOCATION");
                AssertThrows(() => db.CancelOrRecallInvoicePayment(testSupInvId, itemVoid.PaymentId, "VOID_VOUCHER", "BANK", 2_000_000, "CSKH cố xóa phiếu", cskhUserId),
                    "Chặn CSKH hủy phiếu chi trên chứng từ NCC");
                db.CancelOrRecallInvoicePayment(testSupInvId, itemVoid.PaymentId, "VOID_VOUCHER", "BANK", 2_000_000, "Kế toán hủy phiếu chi lập nhầm", keToanUserId);
                Assert(db.Invoices().First(i => i.Id == testSupInvId).Paid == 0 && !db.Payments().Any(p => p.Id == itemVoid.PaymentId),
                    "VOID_VOUCHER phải xóa mềm phiếu khỏi Sổ quỹ và đưa Đã thu/chi chứng từ về 0 ₫.");

                // (c) Đối tác hoàn lại tiền thực tế 1.780.000 ₫ trên khoản đã chi 3.000.000 ₫ (PARTNER_REFUND)
                db.PayInvoice(testSupInvId, 3_000_000, "BANK");
                var itemRefund = db.GetInvoiceSettlementItems(testSupInvId).First(x => x.ItemKind == "ALLOCATION");
                db.CancelOrRecallInvoicePayment(testSupInvId, itemRefund.PaymentId, "PARTNER_REFUND", "BANK", 1_780_000, "NCC chuyển hoàn lại 1.780.000 ₫ vào TK công ty", keToanUserId);

                var invAfterRefund = db.Invoices().First(i => i.Id == testSupInvId);
                var origOutVoucher = db.Payments().First(p => p.Id == itemRefund.PaymentId);
                var counterInVoucher = db.Payments().FirstOrDefault(p => p.Direction == "IN" && p.Amount == 1_780_000 && p.InvoiceNo == invAfterRefund.Code);
                Assert(invAfterRefund.Paid == 1_220_000 && invAfterRefund.Balance == 63_240_000
                       && origOutVoucher.Amount == 3_000_000 && counterInVoucher is not null,
                    $"PARTNER_REFUND phải giữ nguyên phiếu chi 3tr, sinh phiếu thu hoàn tiền 1.78tr và giảm Đã chi trên chứng từ xuống 1.22tr (Paid={invAfterRefund.Paid}).");

                // Chặn hủy khi chứng từ đang Chốt số / Khóa sổ Kế toán
                db.SetInvoiceLock(testSupInvId, true);
                AssertThrows(() => db.ResetAllInvoiceSettlementsToZero(testSupInvId, false, "BANK", "Cố hủy khi khóa sổ", keToanUserId),
                    "Chặn hủy Đã thu/chi khi chứng từ đã Chốt số Kế toán");
                db.SetInvoiceLock(testSupInvId, false);
                db.ResetAllInvoiceSettlementsToZero(testSupInvId, false, "BANK", "Đưa toàn bộ Đã chi về 0 ₫", keToanUserId);
                Assert(db.Invoices().First(i => i.Id == testSupInvId).Paid == 0, "ResetAllInvoiceSettlementsToZero phải đưa Đã thu/chi về 0 ₫.");

                // Dọn sạch chứng từ & phiếu đối ứng test
                db.ActorId = ownerId;
                if (counterInVoucher is not null) db.DeleteCashBookPayment(counterInVoucher.Id);
                db.DeleteInvoice(testSupInvId);

                // 7) Kiểm thử Quản lý tồn kho nâng cao:
                //    - Các Role Quản lý (MANAGER / ADMIN / Owner / Main): Chỉnh sửa Số lượng / Vị trí kho & Xóa mềm (chặn xóa mềm khi có Đơn hoàn thành)
                //    - Nút ẩn chỉ có Role Main: Xem log thao tác sản phẩm & Xóa cứng toàn bộ luồng (Đơn hàng, Phiếu nhập/xuất, Công nợ, Sản phẩm)
                var mgrRoleId = auth.AllRoles().First(r => r.Code == "MANAGER").Id;
                auth.CreateUser(ownerId, "quan_ly_kho_test", "Quản lý Điều hành Test", "QuanLyPass2026", [mgrRoleId]);
                var mgrUserId = auth.AllUsers().First(u => u.Username == "quan_ly_kho_test").Id;
                var mainUserId = Enumerable.Range(1, 50).Select(x => (long)x).First(id => db.IsMainDeveloperUser(id));

                Assert(db.CanManageInventoryStockUser(mgrUserId) && db.CanManageInventoryStockUser(ownerId) && db.CanManageInventoryStockUser(mainUserId)
                       && !db.CanManageInventoryStockUser(staffUserId) && !db.CanManageInventoryStockUser(cskhUserId),
                    "Quyền Chỉnh sửa SL/Vị trí & Xóa mềm tồn kho phải cấp cho các Role Quản lý (MANAGER, ADMIN, Owner, Main) và chặn WAREHOUSE/CSKH.");

                var testPurgeSku = productMaster.Save(ownerId, new ProductMaster.ProductDraft(
                    null, prodGroupId, "Dây cáp TDC Test Purge", "GOODS", "Sợi", UsesImei: false, WarrantyMonths: 6, CustomSku: "DX-TDC-TEST", StandardPriceVnd: 800_000, RenewalPriceVnd: 0));
                var testPurgeProdId = productMaster.Products(includeInactive: true).First(p => p.Sku == testPurgeSku).Id;

                var testKeepSku = productMaster.Save(ownerId, new ProductMaster.ProductDraft(
                    null, prodGroupId, "Phụ kiện Giữ Lại Đa Đơn", "GOODS", "Cái", UsesImei: false, WarrantyMonths: 6, CustomSku: "DX-KEEP-TEST", StandardPriceVnd: 900_000, RenewalPriceVnd: 0));
                var testKeepProdId = productMaster.Products(includeInactive: true).First(p => p.Sku == testKeepSku).Id;

                // Nhập +10 vào Kho 1 (sinh công nợ NCC PURCHASE 10 * 500k = 5.000.000 ₫) & +3 vào sản phẩm Keep
                ops.MoveQuantity(ownerId, testPurgeProdId, wh1Id, loc1Id, 10, true, "Nhập lô cáp TDC 10m", supplierId, 500_000);
                ops.MoveQuantity(ownerId, testKeepProdId, wh2Id, loc2Id, 3, true, "Nhập phụ kiện giữ lại", supplierId, 300_000);

                var (_, movesInitial) = db.ProductQuantityDetails(testPurgeProdId);
                var recvMove1 = movesInitial.First();

                // Thủ kho thường bị chặn sửa & xóa mềm
                AssertThrows(() => db.UpdateQuantityMovement(recvMove1.Id, wh2Id, loc2Id, 6, "Thủ kho cố sửa", staffUserId),
                    "Chặn WAREHOUSE sửa số lượng / vị trí kho");
                AssertThrows(() => db.SoftDeleteQuantityMovement(recvMove1.Id, staffUserId),
                    "Chặn WAREHOUSE xóa mềm giao dịch kho");

                // Role Quản lý (MANAGER) chỉnh sửa SL 10 -> 6 và đổi từ Kho 1 sang Kho 2 -> tự động đồng bộ luôn chứng từ PURCHASE NCC từ 5tr -> 3tr!
                db.UpdateQuantityMovement(recvMove1.Id, wh2Id, loc2Id, 6, "Quản lý điều chỉnh SL 6 tại Kho 2", mgrUserId);
                var (locsAfterEdit, _) = db.ProductQuantityDetails(testPurgeProdId);
                Assert(locsAfterEdit.Where(l => l.WarehouseId == wh1Id).Sum(l => l.Quantity) == 0
                       && locsAfterEdit.Where(l => l.WarehouseId == wh2Id && l.LocationId == loc2Id).Sum(l => l.Quantity) == 6,
                    "Sau khi Quản lý sửa SL & Vị trí kho, tồn Kho 1 phải = 0 và Kho 2 = 6.");
                var syncedPurInv = db.Invoices().First(i => i.Type == "PURCHASE" && (i.Notes ?? "").Contains("DX-TDC-TEST"));
                Assert(syncedPurInv.Total == 3_000_000, $"Chứng từ công nợ NCC phải đồng bộ từ 5tr xuống 3tr (thực tế: {syncedPurInv.Total:N0}).");

                // Role Quản lý tạo thêm 1 phiếu nhập +4 chưa có đơn hoàn thành rồi xóa mềm -> thành công & tự hủy chứng từ PURCHASE của phiếu +4 đó
                ops.MoveQuantity(ownerId, testPurgeProdId, wh1Id, loc1Id, 4, true, "Phiếu nhập nhầm chờ xóa mềm", supplierId, 500_000);
                var tempMove = db.ProductQuantityDetails(testPurgeProdId).Movements.First(m => m.DeltaQty == 4);
                db.SoftDeleteQuantityMovement(tempMove.Id, mgrUserId);
                Assert(db.ProductStockSummaries().First(s => s.ProductId == testPurgeProdId).InStockQty == 6,
                    "Sau khi xóa mềm phiếu nhập nhầm +4, tổng tồn khả dụng phải quay về đúng 6.");

                // Tạo 1 Đơn hoàn thành đơn lẻ (-2 DX-TDC-TEST) & 1 Đơn hoàn thành đa sản phẩm (-2 DX-TDC-TEST @ 800k + -1 DX-KEEP-TEST @ 900k = 2.500.000 ₫)
                var singleCompOrdId = v7Orders.CreateMulti(
                    cskhUserId, cust3Id,
                    [new V7OrderLineDraft(testPurgeProdId, 2, CustomUnitPrice: 800_000)],
                    "HCM", "Đơn lẻ hoàn thành cáp TDC", false, "0909111222", null, "Trần Sale Mới", "Khách Cáp 1",
                    durationMonths: 12, warehouseId: wh2Id, partner: true, installer: "Tự giao", installerEmployeeId: null,
                    deductStock: true, sellerRecordId: seller2Id, noInstallFee: true, orderKind: "RETAIL", completeImmediately: true);

                var multiCompOrdId = v7Orders.CreateMulti(
                    cskhUserId, cust3Id,
                    [
                        new V7OrderLineDraft(testPurgeProdId, 2, CustomUnitPrice: 800_000),
                        new V7OrderLineDraft(testKeepProdId, 1, CustomUnitPrice: 900_000)
                    ],
                    "HCM", "Đơn đa SP hoàn thành", false, "0909111333", null, "Trần Sale Mới", "Khách Cáp Đa SP",
                    durationMonths: 12, warehouseId: wh2Id, partner: true, installer: "Tự giao", installerEmployeeId: null,
                    deductStock: true, sellerRecordId: seller2Id, noInstallFee: true, orderKind: "RETAIL", completeImmediately: true);

                var sumWithComp = db.ProductStockSummaries().First(s => s.ProductId == testPurgeProdId);
                Assert(sumWithComp.InStockQty == 2 && sumWithComp.CompletedOrderCount == 2,
                    $"Tồn sau 2 đơn xuất hoàn thành phải = 2 và CompletedOrderCount = 2 (thực tế: Stock={sumWithComp.InStockQty}, Comp={sumWithComp.CompletedOrderCount}).");

                var compIssueMove = db.ProductQuantityDetails(testPurgeProdId).Movements.First(m => m.IsCompletedOrder);

                // Ràng buộc bắt buộc: Khi có Đơn hàng hoàn thành -> chặn sửa số lượng dòng đơn HT, chặn xóa mềm dòng đơn HT, chặn xóa mềm lô nhập làm âm kho, chặn xóa mềm Sản phẩm!
                AssertThrows(() => db.UpdateQuantityMovement(compIssueMove.Id, wh2Id, loc2Id, 5, "Cố sửa SL đơn HT", mgrUserId),
                    "Chặn đổi số lượng trên giao dịch gắn với đơn hàng đã hoàn thành");
                AssertThrows(() => db.SoftDeleteQuantityMovement(compIssueMove.Id, mgrUserId),
                    "Chặn xóa mềm giao dịch gắn với đơn hàng đã hoàn thành");
                AssertThrows(() => db.SoftDeleteQuantityMovement(recvMove1.Id, mgrUserId),
                    "Chặn xóa mềm phiếu nhập gốc khi hàng đã xuất cho đơn hoàn thành (tránh âm kho)");
                AssertThrows(() => db.SoftDeleteProductFromInventory(testPurgeProdId, mgrUserId),
                    "Chặn xóa mềm sản phẩm khi đã có đơn hàng hoàn thành");
                AssertThrows(() => productMaster.SoftDelete(ownerId, testPurgeProdId),
                    "Chặn xóa mềm sản phẩm từ Danh mục khi đã có đơn hàng hoàn thành");

                // Chặn Owner & Manager gọi tính năng ẩn của Role Main (Xem log SP & Xóa cứng cascade)
                AssertThrows(() => db.GetProductActionLogs(testPurgeProdId, 100, ownerId),
                    "Chặn Owner truy cập API ẩn Xem log SP của Main");
                AssertThrows(() => db.HardPurgeProductCascade(testPurgeProdId, true, mgrUserId),
                    "Chặn Manager truy cập API ẩn Xóa cứng toàn bộ của Main");

                // Role Main gọi Xem log SP -> trả về lịch sử thao tác đầy đủ và tuyệt đối không lộ chuỗi định danh nội bộ
                var mainProdLogs = db.GetProductActionLogs(testPurgeProdId, 200, mainUserId);
                Assert(mainProdLogs.Count >= 4 && mainProdLogs.Any(l => l.ActorDisplay.Contains("quan_ly_kho_test")),
                    $"Log thao tác sản phẩm của Main phải ghi nhận ai đã thao tác gì (count={mainProdLogs.Count}).");

                // Role Main thực thi Xóa cứng toàn bộ (Mode B: deleteProductMaster = true) trên DX-TDC-TEST:
                // -> Phải xóa cứng đơn lẻ singleCompOrdId + hóa đơn SALE/PURCHASE của DX-TDC-TEST,
                // -> Phải gỡ dòng DX-TDC-TEST khỏi đơn đa SP multiCompOrdId và tính lại tổng tiền đơn + hóa đơn SALE về đúng 900.000 ₫!
                var impactBefore = db.GetProductCascadeImpact(testPurgeProdId, mainUserId);
                Assert(impactBefore.OrderCount == 2 && impactBefore.CompletedOrderCount == 2 && impactBefore.InvoiceCount >= 3,
                    $"Thống kê phạm vi xóa cứng chưa chuẩn: Orders={impactBefore.OrderCount}, Comp={impactBefore.CompletedOrderCount}, Inv={impactBefore.InvoiceCount}");

                db.HardPurgeProductCascade(testPurgeProdId, deleteProductMaster: true, actorId: mainUserId);

                Assert(!productMaster.Products(includeInactive: true).Any(p => p.Id == testPurgeProdId),
                    "Sau khi Main xóa cứng Mode B, sản phẩm DX-TDC-TEST phải biến mất hoàn toàn khỏi DB.");
                Assert(!v7Orders.List().Any(o => o.Id == singleCompOrdId),
                    "Đơn hàng hoàn thành đơn lẻ của sản phẩm bị xóa cứng phải được xóa sạch khỏi DB.");

                var multiAfterPurge = v7Orders.List().First(o => o.Id == multiCompOrdId);
                var multiInvAfterPurge = db.Invoices().First(i => i.RefCode == multiAfterPurge.Code && i.Type == "SALE");
                Assert(multiAfterPurge.Lines.Count == 1 && multiAfterPurge.Price == 900_000 && multiInvAfterPurge.Total == 900_000,
                    $"Đơn đa sản phẩm sau khi Main xóa cứng SP cáp phải tự tính lại đúng còn 1 dòng = 900.000 ₫ (thực tế: Lines={multiAfterPurge.Lines.Count}, OrdPrice={multiAfterPurge.Price}, InvTotal={multiInvAfterPurge.Total}).");

                // Dọn sạch SP giữ lại testKeepProdId bằng chính hàm HardPurgeProductCascade của Main để không ảnh hưởng số liệu bước 8!
                db.HardPurgeProductCascade(testKeepProdId, deleteProductMaster: true, actorId: mainUserId);

                // 8) Kiểm thử Quy trình Kiểm kê kho chuẩn ERP lớn (4 bước · Khóa tính năng · Đóng băng kho · Quét IMEI · Kế toán Mở kiểm kê lại):
                var whPerms = auth.AllowedPermissions(staffUserId);
                var mgrPerms = auth.AllowedPermissions(mgrUserId);
                var accPerms = auth.AllowedPermissions(keToanUserId);
                var cskhPerms = auth.AllowedPermissions(cskhUserId);

                Assert(whPerms.Contains(Permissions.QuantityCountView) && whPerms.Contains(Permissions.QuantityCountCreate)
                       && !whPerms.Contains(Permissions.QuantityCountApprove) && !whPerms.Contains(Permissions.QuantityCountReopen) && !whPerms.Contains(Permissions.QuantityCountLock),
                    "Vai trò Thủ kho (WAREHOUSE) chỉ được Xem & Thực kiểm/Gửi duyệt, không được tự Phê duyệt hay Mở kiểm kê lại.");
                Assert(mgrPerms.Contains(Permissions.QuantityCountView) && mgrPerms.Contains(Permissions.QuantityCountCreate)
                       && mgrPerms.Contains(Permissions.QuantityCountApprove) && mgrPerms.Contains(Permissions.QuantityCountLock)
                       && !mgrPerms.Contains(Permissions.QuantityCountReopen),
                    "Vai trò Quản lý (MANAGER) được Mở, Đếm, Phê duyệt & Khóa nhưng không mặc định có đặc quyền Kế toán Mở kiểm kê lại.");
                Assert(accPerms.Contains(Permissions.QuantityCountView) && accPerms.Contains(Permissions.QuantityCountReopen) && accPerms.Contains(Permissions.QuantityCountLock)
                       && !accPerms.Contains(Permissions.QuantityCountApprove),
                    "Vai trò Kế toán (ACCOUNTANT) được Xem, Khóa tính năng/chốt khóa biên bản và Đặc quyền Mở kiểm kê lại (stock_count.quantity.reopen).");
                Assert(!cskhPerms.Contains(Permissions.QuantityCountView),
                    "Vai trò CSKH không mặc định can thiệp vào Kiểm kê tồn kho.");

                // 8a. Khóa / Mở khóa tính năng Kiểm kê kho
                AssertThrows(() => ops.SetStockCountFeatureLock(staffUserId, true, "Thủ kho cố khóa"),
                    "Chặn Thủ kho khóa tính năng Kiểm kê");
                ops.SetStockCountFeatureLock(keToanUserId, true, "Đã chốt sổ kiểm kê kỳ trước");
                Assert(ops.GetStockCountFeatureState().IsLocked, "Trạng thái Khóa tính năng Kiểm kê phải bật.");
                AssertThrows(() => ops.StartCount(staffUserId, wh2Id, loc2Id, "Cố mở khi đang khóa tính năng", "ALL", true, false),
                    "Chặn mở phiên kiểm kê mới khi tính năng Kiểm kê đang bị Khóa");
                ops.SetStockCountFeatureLock(keToanUserId, false, "Mở đợt kiểm kê định kỳ mới");
                Assert(!ops.GetStockCountFeatureState().IsLocked, "Trạng thái Khóa tính năng Kiểm kê phải tắt sau khi mở lại.");

                // 8b. Thủ kho mở phiên tổng hợp (ALL: Số lượng + IMEI) có bật Đóng băng kho (freezeWarehouse = true)
                var preBookWh2 = ops.Balances(ownerId).Where(b => b.ProductId == qtyProdId && b.WarehouseId == wh2Id && b.LocationId == loc2Id).Sum(b => b.Quantity);
                var entCountId = ops.StartCount(staffUserId, wh2Id, loc2Id, "Kiểm kê chuẩn ERP Kho 2", countScope: "ALL", autoPopulate: true, freezeWarehouse: true);

                // Đóng băng xuất/nhập kho vị trí đang đếm
                AssertThrows(() => ops.MoveQuantity(ownerId, qtyProdId, wh2Id, loc2Id, 1, false, "Cố xuất khi kho đang đóng băng kiểm kê"),
                    "Chặn xuất/nhập kho tại vị trí đang bật Đóng băng kiểm kê");

                // Quét đối soát IMEI (1 mã hợp lệ nếu có + 1 mã lạ ngoài sổ -> SURPLUS)
                var anyWh2Imei = db.Stock().FirstOrDefault(s => s.Status == "IN_STOCK" && s.WarehouseId == wh2Id)?.Imei ?? "";
                var scanPayload = string.IsNullOrWhiteSpace(anyWh2Imei) ? "IMEI-LA-999888777" : $"{anyWh2Imei}\nIMEI-LA-999888777";
                var (matchedImeiCnt, surplusImeiCnt) = ops.ScanCountImeis(staffUserId, entCountId, scanPayload, "Quét súng mã vạch kệ A");
                Assert(surplusImeiCnt == 1 && (string.IsNullOrWhiteSpace(anyWh2Imei) ? matchedImeiCnt == 0 : matchedImeiCnt == 1),
                    $"Kết quả quét đối soát IMEI không khớp: Matched={matchedImeiCnt}, Surplus={surplusImeiCnt}");

                // Thủ kho ghi thực kiểm thừa +4 so với tồn sổ rồi bấm Gửi duyệt (SUBMITTED)
                ops.SetCountLine(staffUserId, entCountId, qtyProdId, preBookWh2 + 4, "Đếm thừa +4 tại kệ phụ");
                ops.SubmitCountForApproval(staffUserId, entCountId, "Thủ kho hoàn tất đếm lần 1");
                Assert(ops.Counts(ownerId).First(c => c.Id == entCountId).EffectiveStage == "SUBMITTED",
                    "Sau khi Thủ kho gửi duyệt, trạng thái phiên phải là SUBMITTED.");

                // Khi đã gửi duyệt (SUBMITTED), Thủ kho bị khóa sửa dòng và bị chặn tự phê duyệt!
                AssertThrows(() => ops.SetCountLine(staffUserId, entCountId, qtyProdId, preBookWh2 + 10, "Cố sửa sau khi gửi"),
                    "Chặn Thủ kho tự sửa số đếm khi biên bản đang chờ Quản lý phê duyệt");
                AssertThrows(() => ops.ApproveCount(staffUserId, entCountId),
                    "Chặn Thủ kho tự phê duyệt chênh lệch kiểm kê");

                // Quản lý trả về đếm lại -> Thủ kho chỉnh về +3 & gửi duyệt lại -> Quản lý Phê duyệt (APPROVED)
                ops.ReturnCountToDraft(mgrUserId, entCountId, "Đề nghị đếm lại kệ phụ chính xác");
                Assert(ops.Counts(ownerId).First(c => c.Id == entCountId).EffectiveStage == "DRAFT",
                    "Sau khi Quản lý trả về đếm lại, trạng thái phiên phải quay về DRAFT.");
                ops.SetCountLine(staffUserId, entCountId, qtyProdId, preBookWh2 + 3, "Đã đếm lại chuẩn +3");
                ops.SubmitCountForApproval(staffUserId, entCountId, "Gửi duyệt lần 2");
                ops.ApproveCount(mgrUserId, entCountId);

                var postApproveWh2 = ops.Balances(ownerId).Where(b => b.ProductId == qtyProdId && b.WarehouseId == wh2Id && b.LocationId == loc2Id).Sum(b => b.Quantity);
                Assert(postApproveWh2 == preBookWh2 + 3,
                    $"Sau khi Quản lý duyệt kiểm kê thừa +3, tồn Kho 2 phải tăng từ {preBookWh2} lên {preBookWh2 + 3} (thực tế: {postApproveWh2}).");

                // Kiểm tra ReconcileAccountingData tuyệt đối KHÔNG sinh công nợ NCC ảo cho bút toán kiểm kê thừa (+ADJUST)!
                db.ActorId = 0;
                var (chkPur1, chkSale1, chkRen1, chkSrv1) = db.ReconcileAccountingData();
                Assert(chkPur1 == 0 && chkSale1 == 0 && chkRen1 == 0 && chkSrv1 == 0,
                    $"Kiểm kê thừa (+ADJUST) tuyệt đối không được sinh công nợ NCC ảo (thực tế: {chkPur1},{chkSale1},{chkRen1},{chkSrv1}).");
                db.ActorId = ownerId;

                // 8c. Quản lý chốt khóa biên bản -> Chặn Thủ kho & Quản lý Mở kiểm kê lại -> Cho phép Kế toán Mở kiểm kê lại (đảo bút toán +3 về nguyên trạng!)
                ops.SetCountSessionLock(mgrUserId, entCountId, true);
                Assert(ops.Counts(ownerId).First(c => c.Id == entCountId).IsSessionLocked, "Biên bản phải ở trạng thái Đã chốt khóa.");

                AssertThrows(() => ops.ReopenCount(staffUserId, entCountId, "Thủ kho cố mở lại"),
                    "Chặn Thủ kho mở kiểm kê lại phiên đã duyệt");
                AssertThrows(() => ops.ReopenCount(mgrUserId, entCountId, "Quản lý không có quyền mở lại của Kế toán"),
                    "Chặn Quản lý chưa được cấp quyền stock_count.quantity.reopen mở kiểm kê lại");

                ops.ReopenCount(keToanUserId, entCountId, "Kế toán đối soát cuối kỳ yêu cầu kiểm kê lại chuẩn số gốc");
                var reopenedHdr = ops.Counts(ownerId).First(c => c.Id == entCountId);
                var afterReopenWh2 = ops.Balances(ownerId).Where(b => b.ProductId == qtyProdId && b.WarehouseId == wh2Id && b.LocationId == loc2Id).Sum(b => b.Quantity);
                Assert(reopenedHdr.EffectiveStage == "DRAFT" && !reopenedHdr.IsSessionLocked && reopenedHdr.ReopenCount == 1 && afterReopenWh2 == preBookWh2,
                    $"Sau khi Kế toán Mở kiểm kê lại, phiên phải về DRAFT (ReopenCount=1) và tồn kho đảo về đúng {preBookWh2} (thực tế: Stage={reopenedHdr.EffectiveStage}, Reopen={reopenedHdr.ReopenCount}, Stock={afterReopenWh2}).");

                // Chốt lại đúng số gốc (0 lệch) để khép kín biên bản sạch sẽ (không cần khóa sổ kế toán)
                ops.SetCountLine(staffUserId, entCountId, qtyProdId, preBookWh2, "Đếm lại khớp 100% sổ gốc");
                ops.SubmitCountForApproval(staffUserId, entCountId);
                ops.ApproveCount(mgrUserId, entCountId, "Ghi chú tổng: Đã đối chiếu khớp tồn kho");

                // 8d. Kiểm chứng Mẫu Kiểm kê tổng hợp danh mục đang tồn trong kho (gồm cả SP Số lượng & Thiết bị IMEI theo số lượng + Ghi chú tổng):
                var nasaBookBeforeUni = db.Products().First(p => p.Id == nasaProdAId).StockInHand;
                var uniCountId = ops.StartCount(ownerId, wh1Id, 0, "", "QUANTITY", autoPopulate: true);
                var uniLines = ops.CountLines(ownerId, uniCountId);
                var uniNasaLine = uniLines.FirstOrDefault(l => l.ProductId == nasaProdAId);
                var uniQtyLine = uniLines.FirstOrDefault(l => l.ProductId == qtyProdId);
                Assert(uniNasaLine is not null && uniNasaLine.Book == nasaBookBeforeUni && uniQtyLine is not null && uniLines.All(l => l.Book > 0),
                    "Phiếu kiểm kê mới phải tự động nạp đầy đủ cả sản phẩm Số lượng và Thiết bị IMEI đang tồn > 0 trong kho.");

                ops.SaveCountLinesBatch(
                    ownerId,
                    uniCountId,
                    uniLines.Select(l => (l.Id, l.ProductId, l.ProductId == nasaProdAId ? nasaBookBeforeUni + 2 : l.Book, l.ProductId == nasaProdAId ? "Thừa 2 hộp trên kệ" : "", true)).ToList(),
                    generalNote: "Ghi chú tổng: Kiểm kê khớp thực tế kệ A1");
                ops.ApproveCount(ownerId, uniCountId, "Ghi chú tổng: Kiểm kê khớp thực tế kệ A1");

                var nasaAfterUniPlus = db.Products().First(p => p.Id == nasaProdAId).StockInHand;
                Assert(nasaAfterUniPlus == nasaBookBeforeUni + 2 &&
                       ops.Counts(ownerId).First(c => c.Id == uniCountId).Note == "Ghi chú tổng: Kiểm kê khớp thực tế kệ A1",
                    $"Sau khi duyệt kiểm kê thừa +2 thiết bị IMEI, tồn kho phải khớp {nasaBookBeforeUni + 2} (thực tế: {nasaAfterUniPlus}) và lưu đúng Ghi chú tổng.");

                ops.ReopenCount(ownerId, uniCountId, "Hoàn tác +2 để giữ nguyên số gốc kiểm thử");
                var nasaAfterUniReopen = db.Products().First(p => p.Id == nasaProdAId).StockInHand;
                Assert(nasaAfterUniReopen == nasaBookBeforeUni,
                    $"Sau khi mở kiểm kê lại, tồn kho thiết bị IMEI phải hoàn về đúng {nasaBookBeforeUni} (thực tế: {nasaAfterUniReopen}).");
                var uniLinesReopened = ops.CountLines(ownerId, uniCountId);
                ops.SaveCountLinesBatch(ownerId, uniCountId, uniLinesReopened.Select(l => (l.Id, l.ProductId, l.Book, "", true)).ToList(), "Khớp 100%");
                ops.ApproveCount(ownerId, uniCountId, "Khớp 100%");

                // 9) Kiểm thử Danh mục Lý do hủy gia hạn & Quản lý Hủy gia hạn — Lý do — Thời gian trên /devices:
                Assert(VnLabels.DeviceStatus("EXPIRED") == "Hết hạn" && VnLabels.DeviceStatus("CANCELLED_RENEWAL") == "Hủy gia hạn",
                    "Nhãn trạng thái Thiết bị phải chuẩn 'Hết hạn' và 'Hủy gia hạn'.");

                var seededReasons = db.RenewalCancelReasons(includeInactive: true);
                Assert(seededReasons.Count >= 6 && seededReasons.All(r => r.IsActive),
                    $"Hệ thống phải khởi tạo sẵn tối thiểu 6 lý do hủy gia hạn mặc định (thực tế: {seededReasons.Count}).");

                var customReasonId = db.SaveRenewalCancelReason(null, "Xe thanh lý chuyển vùng", "Khách bán xe sang tỉnh khác", 70, true, ownerId);
                db.SaveRenewalCancelReason(customReasonId, "Xe đã thanh lý chuyển vùng", "Đã cập nhật nội dung lý do hủy", 65, true, ownerId);
                var updatedReason = db.RenewalCancelReasons(includeInactive: true).First(r => r.Id == customReasonId);
                Assert(updatedReason.Name == "Xe đã thanh lý chuyển vùng" && updatedReason.SortOrder == 65,
                    "Thêm mới và cập nhật Danh mục Lý do hủy gia hạn phải lưu chính xác.");

                // Thiết bị đang còn hạn hoạt động -> chặn bấm Hủy gia hạn (chỉ cho phép trên thiết bị Hết hạn)
                var activeDevSample = db.Devices().First(d => !d.IsPreDeclared && !d.IsRenewalCancelled && DateTime.Parse(d.ExpiresAt) >= DateTime.Today);
                Assert(string.IsNullOrEmpty(activeDevSample.CancelReason),
                    "Thiết bị không bị hủy gia hạn bắt buộc để trống trường Lý do hủy trên dữ liệu.");
                AssertThrows(() => db.CancelDeviceRenewal(activeDevSample.ActivationId, customReasonId, null, cskhUserId),
                    "Chặn Hủy gia hạn đối với thiết bị vẫn đang còn hạn hoạt động");

                // Khai báo 1 thiết bị đã Hết hạn -> Hủy gia hạn -> Kiểm tra Lý do hủy & Thời gian -> Khôi phục -> Hủy lại & Lập đơn gia hạn tự gỡ hủy
                db.ActorId = cskhUserId;
                var expActId = db.CreateManualDeviceActivation(
                    customerId: cust3Id,
                    productId: f14ProdId,
                    imei: "1200099911",
                    plateNo: "60H-999.11",
                    ownerName: "Chủ xe Test Hủy GH",
                    ownerPhone: "0909999111",
                    activatedAt: "2024-11-01",
                    expiresAt: "2025-11-01",
                    sellerId: seller2Id,
                    deviceTypeLabel: "NASAGPS",
                    status: "ACTIVE",
                    vinNo: "SK99911",
                    notes: "Thiết bị hết hạn test hủy gia hạn");
                db.ActorId = ownerId;

                var expDevBefore = db.Devices().First(d => d.ActivationId == expActId);
                Assert(!expDevBefore.IsRenewalCancelled && expDevBefore.CancelReason == "",
                    "Trước khi hủy gia hạn, thiết bị hết hạn phải có IsRenewalCancelled=false và CancelReason rỗng.");

                db.CancelDeviceRenewal(expActId, customReasonId, "Bán xe về Cần Thơ", cskhUserId);
                var expDevCancelled = db.Devices().First(d => d.ActivationId == expActId);
                var cancelHistAfter1 = db.CancelledRenewalHistory();
                var reasonUsageAfter1 = db.RenewalCancelReasons(includeInactive: true).First(r => r.Id == customReasonId);
                Assert(expDevCancelled.IsRenewalCancelled
                       && expDevCancelled.CancelReasonId == customReasonId
                       && expDevCancelled.CancelReason == "Xe đã thanh lý chuyển vùng — Bán xe về Cần Thơ"
                       && !string.IsNullOrWhiteSpace(expDevCancelled.CancelledRenewalAt)
                       && reasonUsageAfter1.UsageCount == 1
                       && cancelHistAfter1.Any(h => h.ActivationId == expActId && h.Action == "CANCEL" && h.ReasonText.Contains("Xe đã thanh lý chuyển vùng")),
                    $"Sau khi Hủy gia hạn: Trạng thái, Lý do hủy ('{expDevCancelled.CancelReason}'), Thời gian hủy ('{expDevCancelled.CancelledRenewalAt}') và Nhật ký Quản lý Hủy gia hạn phải đầy đủ.");

                // Khôi phục lại chờ gia hạn -> Lý do hủy trên dữ liệu phải tự xóa trống ("")
                db.RestoreCancelledDeviceRenewal(expActId, "Khách liên hệ xin gia hạn lại", cskhUserId);
                var expDevRestored = db.Devices().First(d => d.ActivationId == expActId);
                Assert(!expDevRestored.IsRenewalCancelled && expDevRestored.CancelReason == ""
                       && db.CancelledRenewalHistory().Any(h => h.ActivationId == expActId && h.Action == "RESTORE"),
                    "Sau khi Khôi phục gia hạn, thiết bị phải trở về trạng thái Hết hạn và trường Lý do hủy trên dữ liệu phải bỏ trống.");

                // Hủy lại rồi lập Đơn gia hạn GH7 -> Hệ thống tự động mở lại hoạt động và xóa trống Lý do hủy
                db.CancelDeviceRenewal(expActId, customReasonId, null, cskhUserId);
                var (autoClearRenOrdId, _, _, _) = v7Orders.CreateRenewalOrder(
                    cskhUserId, null, [new V7RenewalLineDraft(expActId, CustomPriceVnd: 960_000)],
                    durationMonths: 12, renewedDate: DateTime.Today.ToString("yyyy-MM-dd"), sellerRecordId: seller2Id, notes: "Khách gia hạn trở lại");
                var expDevAfterRenew = db.Devices().First(d => d.ActivationId == expActId);
                Assert(!expDevAfterRenew.IsRenewalCancelled && expDevAfterRenew.CancelReason == "",
                    "Khi lập Đơn gia hạn mới cho thiết bị từng hủy gia hạn, hệ thống phải tự động gỡ cờ Hủy gia hạn và xóa trống Lý do hủy.");

                // Dọn sạch đơn & thiết bị test mục 9
                v7Orders.SoftDeleteOrder(ownerId, autoClearRenOrdId);
                db.SoftDeleteDeviceActivation(expActId, ownerId);

                // 10) Kiểm thử Bảng điều hành tổng quan mới (Doanh thu Tháng/Năm, Tỉ lệ gia hạn KH & Lý do hủy, Giá vốn & Lãi ròng, Tổng tiền KH & NCC):
                var execAll = db.ExecutiveDashboard(null, null);
                var execYear = db.ExecutiveDashboard(DateTime.Today.Year, null);
                var execMonth = db.ExecutiveDashboard(DateTime.Today.Year, DateTime.Today.Month);
                Assert(execYear.MonthlySeries.Count == 12
                       && execAll.YearlySeries.Count >= 1
                       && execAll.TotalRevenueVnd == execAll.SaleRevenueVnd + execAll.RenewalRevenueVnd
                       && execAll.TotalCostsVnd == execAll.TotalCogsVnd + execAll.OperatingExpenseVnd
                       && execAll.NetProfitVnd == execAll.TotalRevenueVnd - execAll.TotalCostsVnd
                       && execAll.CustomerOrderCount > 0 && execAll.CustomerTotalVnd == execAll.TotalRevenueVnd
                       && execAll.SupplierOrderCount > 0 && execAll.SupplierTotalVnd > 0
                       && execAll.CustomerRenewalShares.Count > 0
                       && execAll.CancelReasonShares.Count >= 6
                       && execMonth.SelectedYear == DateTime.Today.Year && execMonth.SelectedMonth == DateTime.Today.Month,
                    $"ExecutiveDashboard không khớp công thức: Rev={execAll.TotalRevenueVnd}, Cogs={execAll.TotalCogsVnd}, OpEx={execAll.OperatingExpenseVnd}, Net={execAll.NetProfitVnd}, CustOrd={execAll.CustomerOrderCount}, SupOrd={execAll.SupplierOrderCount}");

                // 11) Kiểm thử Báo cáo Tài chính (Báo cáo kết quả hoạt động kinh doanh — Giao diện PDF & Xuất Excel chuẩn mẫu):
                var finStmt = db.FinancialIncomeStatement(DateTime.Today.Year, null, "ACTIVE_MONTHS", "Chi nhánh Hồ Chí Minh");
                var finStmtSingle = db.FinancialIncomeStatement(DateTime.Today.Year, DateTime.Today.Month, "SINGLE_MONTH", "Chi nhánh Hồ Chí Minh");
                long LVal(Models.FinancialIncomeStatementVm s, string code) => s.Lines.First(l => l.Code == code).TotalValue;
                Assert(finStmt.Columns.Count >= 1
                       && finStmtSingle.Columns.Count == 1
                       && finStmtSingle.Columns[0].Label == $"T{DateTime.Today.Month}.{DateTime.Today.Year}"
                       && LVal(finStmt, "1") > 0
                       && LVal(finStmt, "2") == LVal(finStmt, "2.1") + LVal(finStmt, "2.2")
                       && LVal(finStmt, "3") == LVal(finStmt, "1") - LVal(finStmt, "2")
                       && LVal(finStmt, "5") == LVal(finStmt, "3") - LVal(finStmt, "4")
                       && LVal(finStmt, "7") == LVal(finStmt, "5") - LVal(finStmt, "6")
                       && LVal(finStmt, "10") == (LVal(finStmt, "7") + LVal(finStmt, "8")) - LVal(finStmt, "9")
                       && finStmt.DetailEntries.Count > 0,
                    "Báo cáo kết quả hoạt động kinh doanh (1..10) phải khớp tuyệt đối toàn bộ đẳng thức kế toán.");

                var finStmtXlsx = ExcelExporter.BuildFinancialIncomeStatementWorkbook(finStmt);
                Assert(finStmtXlsx.Length > 1500 && finStmtXlsx[0] == 'P' && finStmtXlsx[1] == 'K',
                    "Xuất file Excel Báo cáo kết quả hoạt động kinh doanh phải sinh gói .xlsx chuẩn 2 sheet Tổng & Chi tiết.");

                db.ActorId = 0;
                var (finPur, finSale, finRen, finSrv) = db.ReconcileAccountingData();
                Assert(finPur == 0 && finSale == 0 && finRen == 0 && finSrv == 0,
                    $"Đối soát tổng thể cuối cùng ReconcileAccountingData phải khớp tuyệt đối 0 lệch (thực tế: {finPur},{finSale},{finRen},{finSrv}).");
                db.ActorId = ownerId;

                return $"Gia hạn +1 năm ({dev1After.ExpiresAt}) · Đồng bộ tuyệt đối Đơn hàng (SO7/TM7/GH7) ↔ Kho ↔ Thiết bị ↔ Kế toán (0 sai lệch).";
            });

            // =========================================================================
            // 8. KIỂM TOÁN TỰ ĐỘNG, CHỐNG XÓA CỨNG & TOÀN VẸN DỮ LIỆU
            // =========================================================================
            Step("8. Kiểm toán & Toàn vẹn DB", "Kiểm tra Chống xóa cứng (SOFT_DELETE_ONLY), Nhật ký JSON & Xuất Excel (.xlsx)", () =>
            {
                // Chặn xóa cứng
                AssertThrows(() =>
                {
                    using var c = new SqliteConnection($"Data Source={dbPath};Foreign Keys=True");
                    c.Open();
                    using var cmd = c.CreateCommand();
                    cmd.CommandText = "DELETE FROM customers WHERE id=$id";
                    cmd.Parameters.AddWithValue("$id", customerId);
                    cmd.ExecuteNonQuery();
                }, "Trigger chặn xóa cứng SOFT_DELETE_ONLY");

                var eventCount = audit.Count();
                Assert(eventCount > 25, $"Bảng activity_events phải ghi nhận đầy đủ các sự kiện (hiện có {eventCount}).");

                var invXlsx = ExcelExporter.BuildInventoryWorkbook(db);
                var prodXlsx = ExcelExporter.BuildProductCatalogWorkbook(productMaster);
                var finXlsx = ExcelExporter.BuildInvoicesWorkbook(db);
                var qtyXlsx = ExcelExporter.BuildQuantityLedgerWorkbook(ops, ownerId);
                var cashXlsx = ExcelExporter.BuildCashBookWorkbook(db);
                var customTwoSheetXlsx = ExcelExporter.BuildTwoSheetWorkbook(
                    "BÁO CÁO KHÁCH HÀNG TEST",
                    "Kỳ kiểm thử tự động",
                    ["STT", "Nhóm KH", "Số lượng"],
                    [[1, "HTX", 5], ["—", "TỔNG CỘNG", 5]],
                    ["STT", "Mã KH", "Tên KH"],
                    [[1, "KH001", "HTX Nam Thắng"]]);
                Assert(invXlsx.Length > 200 && prodXlsx.Length > 200 && finXlsx.Length > 200 && qtyXlsx.Length > 200 && cashXlsx.Length > 200 && customTwoSheetXlsx.Length > 200, "Dữ liệu xuất Excel (.xlsx) không được rỗng.");

                static bool HasValidTwoSheetStructure(byte[] xlsxBytes)
                {
                    using var ms = new MemoryStream(xlsxBytes);
                    using var za = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read);
                    var wbEntry = za.GetEntry("xl/workbook.xml");
                    var relsEntry = za.GetEntry("xl/_rels/workbook.xml.rels");
                    var ctEntry = za.GetEntry("[Content_Types].xml");
                    var s1Entry = za.GetEntry("xl/worksheets/sheet1.xml");
                    var s2Entry = za.GetEntry("xl/worksheets/sheet2.xml");
                    if (wbEntry is null || relsEntry is null || ctEntry is null || s1Entry is null || s2Entry is null)
                        return false;

                    string ReadEntry(System.IO.Compression.ZipArchiveEntry e)
                    {
                        using var sr = new StreamReader(e.Open(), System.Text.Encoding.UTF8);
                        return sr.ReadToEnd();
                    }

                    var wbXml = ReadEntry(wbEntry);
                    var relsXml = ReadEntry(relsEntry);
                    var ctXml = ReadEntry(ctEntry);
                    var s1Xml = ReadEntry(s1Entry);
                    var s2Xml = ReadEntry(s2Entry);

                    return wbXml.Contains("name=\"Tổng\"")
                        && wbXml.Contains("name=\"Chi tiết\"")
                        && relsXml.Contains("worksheets/sheet1.xml")
                        && relsXml.Contains("worksheets/sheet2.xml")
                        && ctXml.Contains("/xl/worksheets/sheet1.xml")
                        && ctXml.Contains("/xl/worksheets/sheet2.xml")
                        && s1Xml.Contains("Ghi chú")
                        && s2Xml.Contains("Ghi chú")
                        && s1Xml.Contains("tabSelected=\"1\"")
                        && !s2Xml.Contains("tabSelected=\"1\"");
                }
                Assert(
                    HasValidTwoSheetStructure(invXlsx) &&
                    HasValidTwoSheetStructure(prodXlsx) &&
                    HasValidTwoSheetStructure(finXlsx) &&
                    HasValidTwoSheetStructure(qtyXlsx) &&
                    HasValidTwoSheetStructure(cashXlsx) &&
                    HasValidTwoSheetStructure(customTwoSheetXlsx),
                    "Tất cả luồng xuất báo cáo tổng hợp Excel (.xlsx) bắt buộc phải có đúng 2 sheet 'Tổng' & 'Chi tiết' kèm cột 'Ghi chú'.");

                var (ensuredHeaders, ensuredRows) = ExcelExporter.EnsureNoteColumn(["STT", "Mã"], [[1, "A"]]);
                Assert(ensuredHeaders.Count == 3 && ensuredHeaders[2] == "Ghi chú" && ensuredRows[0].Length == 3,
                    "ExcelExporter.EnsureNoteColumn phải luôn đảm bảo bổ sung cột 'Ghi chú' ở mọi file Excel.");

                var sampleLogoBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
                var partnerNoticeBytes = ExcelExporter.BuildPartnerExpiryNoticeWorkbook(
                    "Gia han 2026-11",
                    new DateTime(2026, 11, 1),
                    new DateTime(2026, 11, 30),
                    "HTX VẬN TẢI NAM THẮNG KIÊN GIANG",
                    [
                        new ExcelExporter.PartnerExpiryNoticeItem(
                            "HTX VẬN TẢI NAM THẮNG KIÊN GIANG",
                            ExcelExporter.FormatFriendlyDeviceName("XANHGPS"),
                            "68H08931",
                            "095AAE9FAX",
                            "Võ Cường Em",
                            "2025-11-29",
                            "2026-11-29")
                    ],
                    sampleLogoBytes);
                using (var zStream = new MemoryStream(partnerNoticeBytes))
                using (var zArch = new System.IO.Compression.ZipArchive(zStream, System.IO.Compression.ZipArchiveMode.Read))
                {
                    Assert(zArch.GetEntry("xl/media/image1.png") is not null && zArch.GetEntry("xl/drawings/drawing1.xml") is not null,
                        "File Excel mẫu gửi Đối tác phải nhúng đầy đủ logo image1.png & drawing1.xml chuẩn OpenXML.");
                    using var sr = new StreamReader(zArch.GetEntry("xl/worksheets/sheet1.xml")!.Open());
                    var sheetXml = sr.ReadToEnd();
                    Assert(sheetXml.Contains("CÔNG TY TNHH TM DV TRƯỜNG NHẬT MINH")
                           && sheetXml.Contains("THÔNG BÁO CÁC THIẾT BỊ ĐẾN HẠN GIA HẠN")
                           && sheetXml.Contains("TỪ NGÀY 01/11/2026 ĐẾN HẾT NGÀY 30/11/2026")
                           && sheetXml.Contains("Kính gửi:")
                           && sheetXml.Contains("HTX VẬN TẢI NAM THẮNG KIÊN GIANG")
                           && sheetXml.Contains("095AAE9FAX")
                           && sheetXml.Contains("29/11/2026")
                           && sheetXml.Contains("Bộ phận Chăm sóc Khách hàng"),
                        "Nội dung XML sheet1 của file Excel mẫu gửi Đối tác thiếu các thành phần bắt buộc.");
                }

                var dash = db.Dashboard();
                var profit = db.ApproxGrossProfit();
                Assert(dash.Active == 7 && dash.Revenue > 0, $"Chỉ số Dashboard không khớp: Active={dash.Active}, Revenue={dash.Revenue}");

                return $"Đã ghi {eventCount} sự kiện Audit JSON · Chặn xóa cứng thành công · Dashboard & 5 luồng xuất Excel (.xlsx) hoạt động chuẩn.";
            });

            // =========================================================================
            // 9. KIỂM ĐỊNH RÀNG BUỘC & IMPORT THIẾT BỊ CHUẨN 12 CỘT (.XLSX / .CSV)
            // =========================================================================
            Step("9. Import Thiết bị 12 cột", "Kiểm tra Chặn lệch cột/sai IMEI, Khôi phục biển số E+, Chống đảo ngày, Bảo vệ Kho & GH7", () =>
            {
                // 9A. Chặn file sai cấu trúc tiêu đề 12 cột (chống lặp lại lỗi lệch cột 'BIỂNSỐ')
                var badHeaderCsv = "STT,Biển số,Tài khoản,Tên thiết bị,IMEI\n1,50E16157,50E16157,NASA4G,1800008444";
                var badHeaderRes = deviceImporter.ImportFromCsvText(badHeaderCsv, dryRun: false, actorId: ownerId);
                Assert(!badHeaderRes.Committed && badHeaderRes.RejectedErrorCount > 0, "Phải chặn file không đúng 12 cột tiêu đề chuẩn.");

                // 9B. Chặn dòng sai định dạng IMEI ('BIỂNSỐ') hoặc sai Tên Thiết bị ('UNKNOWN_GPS')
                var badRowCsv = "STT,Biển số xe/Số khung,Số EMEI Thiết bị,Tên Thiết bị,Tên Đại lý,Tên Khách hàng,SĐT Khách hàng,Trạng thái thiết bị,Ngày kích hoạt,Ngày hết hạn,Ngày gia hạn gần nhất (nếu có),Số lần gia hạn\n" +
                                "1,50E16157,BIỂNSỐ,XANHGPS,HTX Tân Đại Thành,Nguyễn A,0909123456,Hoạt động,20/10/2026,20/10/2027,0,0\n" +
                                "2,51H12345,861385079999111,UNKNOWN_GPS,HTX Tân Đại Thành,Nguyễn B,0909123456,Hoạt động,20/10/2026,20/10/2027,0,0";
                var badRowRes = deviceImporter.ImportFromCsvText(badRowCsv, dryRun: false, actorId: ownerId);
                Assert(!badRowRes.Committed && badRowRes.RejectedErrorCount == 2, $"Phải chặn đúng 2 dòng sai IMEI/Tên TB (thực tế: {badRowRes.RejectedErrorCount}).");

                // 9C. Kiểm tra bảo vệ IN_STOCK tồn kho, bảo vệ hạn GH7 ERP, khôi phục biển số 6.8E+259 -> 68E00258, gỡ dấu phẩy IMEI & chống đảo tháng/ngày
                var inStockUnit = db.Stock().First(s => s.Status == "IN_STOCK");
                var activeRen = db.Renewals().First();
                var renewedDev = db.Devices().First(d => d.ActivationId == activeRen.ActivationId);
                var expectedProtectedExp = renewedDev.ExpiresAt;

                var validXlsxBytes = ExcelExporter.BuildWorkbook(
                    "Update",
                    [
                        "STT", "Biển số xe/Số khung", "Số EMEI Thiết bị", "Tên Thiết bị", "Tên Đại lý",
                        "Tên Khách hàng", "SĐT Khách hàng", "Trạng thái thiết bị", "Ngày kích hoạt",
                        "Ngày hết hạn", "Ngày gia hạn gần nhất (nếu có)", "Số lần gia hạn", "Ghi chú"
                    ],
                    [
                        // Dòng 1: Mới hoàn toàn, biển số bị lỗi khoa học 6.8E+259 -> 68E00258, IMEI có dấu phẩy, SĐT mất số 0 đầu + có cột Ghi chú
                        [1, "6.8E+259", "12,509,999,888", "NASAGPS", renewedDev.Customer, "Trần Văn C", "912345678", "Hoạt động", "27/10/2026", "27/10/2027", "0", 0, "Ghi chú xe import mẫu"],
                        // Dòng 2: Trùng IMEI đang IN_STOCK trong Kho -> Phải giữ nguyên IN_STOCK (ProtectedInStockCount = 1)
                        [2, "51F99887", inStockUnit.Imei, "NASAGPS", renewedDev.Customer, "Lê Văn D", "#REF!", "Hoạt động", "25/10/2026", "25/10/2027", "0", 0, ""],
                        // Dòng 3: Trùng thiết bị đã có đơn gia hạn GH7 trong ERP nhưng file đưa hạn cũ thấp hơn -> Phải bảo vệ hạn GH7
                        [3, renewedDev.Plate, renewedDev.Imei, "NASAGPS", renewedDev.Customer, "Chủ xe GH", "", "Hoạt động", "15/10/2026", "15/10/2027", "0", 0, ""]
                    ]);

                using var ms = new MemoryStream(validXlsxBytes);
                var dryRes = deviceImporter.ImportFromStream(ms, "test-import.xlsx", dryRun: true, actorId: ownerId);
                Assert(dryRes.DryRun && !dryRes.Committed && dryRes.RejectedErrorCount == 0 && dryRes.InsertedNewCount == 1 && dryRes.ProtectedInStockCount == 1,
                    $"Dry-run không khớp kỳ vọng: Err={dryRes.RejectedErrorCount}, Ins={dryRes.InsertedNewCount}, Prot={dryRes.ProtectedInStockCount}");

                ms.Position = 0;
                var commitRes = deviceImporter.ImportFromStream(ms, "test-import.xlsx", dryRun: false, actorId: ownerId);
                Assert(commitRes.Committed && commitRes.InsertedNewCount == 1 && commitRes.ProtectedInStockCount == 1, "Commit import phải thành công.");

                var allDevs = db.Devices();
                var importedNew = allDevs.FirstOrDefault(d => d.Imei == "12509999888");
                Assert(importedNew is not null && importedNew.Plate == "68E00258" && importedNew.OwnerPhone == "0912345678" && importedNew.Notes == "Ghi chú xe import mẫu",
                    $"Khôi phục biển số E+ / IMEI dấu phẩy / SĐT / Ghi chú chưa chuẩn: Plate={importedNew?.Plate}, Phone={importedNew?.OwnerPhone}, Notes={importedNew?.Notes}");

                Assert(db.Stock().First(s => s.Imei == inStockUnit.Imei).Status == "IN_STOCK", "IMEI đang tồn kho phải được giữ nguyên IN_STOCK.");
                Assert(allDevs.First(d => d.Imei == renewedDev.Imei).ExpiresAt == expectedProtectedExp, "Không được hạ ngày hết hạn thấp hơn phiếu gia hạn GH7 trong ERP.");

                db.ActorId = 0;
                var (pDiff, sDiff, rDiff, srvDiff) = db.ReconcileAccountingData();
                Assert(pDiff == 0 && sDiff == 0 && rDiff == 0 && srvDiff == 0, "Import thiết bị tuyệt đối không được sinh công nợ / hóa đơn ảo.");
                db.ActorId = ownerId;

                return $"Chặn chuẩn file lệch cột & IMEI lỗi · Khôi phục '6.8E+259'→'68E00258' · Bảo vệ IN_STOCK & hạn GH7 · 0 công nợ ảo.";
            });

            // =========================================================================
            // 10. NÂNG CẤP SẢN PHẨM QUẢN LÝ SỐ LƯỢNG → QUẢN LÝ THEO IMEI & CHUYỂN LUỒNG ĐƠN HOÀN THÀNH
            // =========================================================================
            Step("10. Nâng cấp SP Số lượng → IMEI", "Chuyển [CAM035] từ Số lượng sang IMEI: Tách dòng đơn Hoàn thành & Ký gửi SL=1, Bổ sung IMEI kích hoạt & 0 công nợ trùng", () =>
            {
                // 1. Tạo sản phẩm Camera ban đầu quản lý theo Số lượng (UsesImei = false) & nhập 7 cái vào kho
                var camSku = productMaster.Save(ownerId, new ProductMaster.ProductDraft(
                    null, prodGroupId, "Camera Hành trình CM035 Test", "GOODS", "Cái", UsesImei: false, WarrantyMonths: 12, CustomSku: "CAM035_TEST", StandardPriceVnd: 650_000, RenewalPriceVnd: 0));
                var camProd = productMaster.Products().First(p => p.Sku == camSku);
                Assert(!camProd.UsesImei, "Sản phẩm ban đầu phải là quản lý theo Số lượng.");
                catalog.SetSupplierGroupPrice(ownerId, supGroupId, camProd.Id, 550_000, DateTime.Today);
                catalog.SetCustomerGroupPrice(ownerId, custGroupId, camProd.Id, 650_000, 780_000, 0, DateTime.Today);

                ops.MoveQuantity(ownerId, camProd.Id, wh1Id, loc1Id, 7, incoming: true, "Nhập 7 camera CM035_TEST", supplierId, 550_000);

                // 2. Tạo 1 Đơn lắp đặt trực tiếp 1 cái (đã hoàn thành), 1 Đơn ký gửi 2 cái đang giữ (HELD), và 1 Đơn ký gửi 3 cái đã nghiệm thu hết sang Đơn hoàn thành con (SL=3) => còn tồn kho 1 cái
                var directSoId = v7Orders.CreateMulti(
                    actor: ownerId,
                    customer: customerId,
                    items: [new V7OrderLineDraft(camProd.Id, 1, CustomUnitPrice: 650_000)],
                    address: "Đồng Tháp",
                    notes: "Đơn lắp lẻ 1 camera trước khi bật IMEI",
                    cod: false,
                    customerPhone: "0908888999",
                    installAt: null,
                    saleSource: "Trực tiếp",
                    contactName: "66A50115",
                    durationMonths: 12,
                    warehouseId: wh1Id,
                    partner: false,
                    installer: "Kỹ thuật TNM",
                    installerEmployeeId: null,
                    deductStock: true,
                    completeImmediately: true);

                var (heldKgId, _, _) = v7Orders.CreateConsignmentOrder(
                    actor: ownerId,
                    holderType: "CUSTOMER",
                    customerId: customerId,
                    technicianEmployeeId: null,
                    supplierId: null,
                    partnerHolderName: null,
                    warehouseId: wh1Id,
                    items: [new V7OrderLineDraft(camProd.Id, 2, CustomUnitPrice: 650_000)],
                    address: "Đồng Tháp",
                    notes: "Ký gửi 2 camera đang giữ");

                var (consumedKgId, _, _) = v7Orders.CreateConsignmentOrder(
                    actor: ownerId,
                    holderType: "CUSTOMER",
                    customerId: customerId,
                    technicianEmployeeId: null,
                    supplierId: null,
                    partnerHolderName: null,
                    warehouseId: wh1Id,
                    items: [new V7OrderLineDraft(camProd.Id, 3, CustomUnitPrice: 702_000)],
                    address: "Đồng Tháp",
                    notes: "Ký gửi 3 camera nghiệm thu hết");
                var consumedKgLine = v7Orders.List().First(o => o.Id == consumedKgId).Lines.Single();
                var batchRes = v7Orders.ConsumeConsignmentBatch(
                    actor: ownerId,
                    consignmentOrderId: consumedKgId,
                    consumeItems: [new V7ConsignmentConsumeDraft(consumedKgLine.Id, 3, "", "", "", 702_000)]);
                var childSoId = batchRes.ChildOrderId;
                var childSoCode = batchRes.ChildOrderCode;
                var directSoCode = v7Orders.List().First(o => o.Id == directSoId).Code;

                var invCountBefore = db.Invoices().Count;
                var childInvBefore = db.Invoices().First(i => i.Type == "SALE" && i.RefCode == childSoCode).Total;
                var directInvBefore = db.Invoices().First(i => i.Type == "SALE" && i.RefCode == directSoCode).Total;

                // 3. Tích chọn "Quản lý theo IMEI / số sê-ri" trên Danh mục sản phẩm & Lưu thay đổi
                productMaster.Save(ownerId, new ProductMaster.ProductDraft(
                    camProd.Id, prodGroupId, "Camera Hành trình CM035 Test", "GOODS", "Cái", UsesImei: true, WarrantyMonths: 12, CustomSku: camSku, StandardPriceVnd: 650_000, RenewalPriceVnd: 0));

                var updatedProd = productMaster.Products().First(p => p.Id == camProd.Id);
                Assert(updatedProd.UsesImei && updatedProd.StockInHand == 1,
                    $"Sau khi nâng cấp IMEI, UsesImei phải = true và Tồn khả dụng = 1 (thực tế: UsesImei={updatedProd.UsesImei}, StockInHand={updatedProd.StockInHand}).");

                var stockSum = db.ProductStockSummaries().First(s => s.ProductId == camProd.Id);
                Assert(stockSum.IsSerialized && stockSum.InStockQty == 1 && stockSum.ConsignedOrTechQty == 2 && stockSum.InstalledQty == 4,
                    $"Tổng hợp Kho IMEI sau chuyển đổi sai: Tồn={stockSum.InStockQty}, Ký gửi={stockSum.ConsignedOrTechQty}, Đã lắp={stockSum.InstalledQty}");

                // 4. Kiểm tra các đơn đã hoàn thành chuyển sang luồng "Chờ nhập X IMEI" và tách từng dòng SL = 1
                var allOrds = v7Orders.List();
                var directSo = allOrds.First(o => o.Id == directSoId);
                Assert(directSo.HasMissingImei && directSo.MissingImeiCount == 1 && directSo.Lines.Count == 1 && directSo.Lines[0].IsSerialized,
                    $"Đơn hoàn thành 1 SP phải chuyển sang Chờ nhập 1 IMEI (thực tế: HasMissing={directSo.HasMissingImei}, Count={directSo.MissingImeiCount}).");

                var childSo = allOrds.First(o => o.Id == childSoId);
                Assert(childSo.HasMissingImei && childSo.MissingImeiCount == 3 && childSo.Lines.Count == 3 && childSo.Lines.All(l => l.Quantity == 1 && l.IsSerialized),
                    $"Đơn hoàn thành 3 SP phải tách thành 3 dòng SL=1 Chờ nhập 3 IMEI (thực tế: Lines={childSo.Lines.Count}, Missing={childSo.MissingImeiCount}).");

                var parentKg = allOrds.First(o => o.Id == consumedKgId);
                Assert(parentKg.Lines.Count == 3 && parentKg.Lines.All(l => l.Quantity == 1 && l.ConsignmentLineStatus == "INSTALLED"),
                    $"Đơn ký gửi cha đã tất toán phải tách thành 3 dòng INSTALLED SL=1 (thực tế: {parentKg.Lines.Count}).");

                var heldKg = allOrds.First(o => o.Id == heldKgId);
                Assert(heldKg.Lines.Count == 2 && heldKg.Lines.All(l => l.Quantity == 1 && l.ConsignmentLineStatus == "HELD" && string.IsNullOrEmpty(l.Imei)),
                    $"Đơn ký gửi đang giữ phải tách thành 2 dòng HELD SL=1 ẩn danh IMEI (thực tế: {heldKg.Lines.Count}).");

                // 5. Đối soát Kế toán không được sinh trùng bất kỳ hóa đơn NCC hay Khách hàng nào
                db.ActorId = 0;
                var (pRecon, sRecon, rRecon, srvRecon) = db.ReconcileAccountingData();
                db.ActorId = ownerId;
                Assert(pRecon == 0 && sRecon == 0 && rRecon == 0 && srvRecon == 0 && db.Invoices().Count == invCountBefore,
                    $"Chuyển đổi sang IMEI không được sinh thêm hóa đơn trùng (p={pRecon}, s={sRecon}, totalBefore={invCountBefore}, totalAfter={db.Invoices().Count}).");
                Assert(db.Invoices().First(i => i.Type == "SALE" && i.RefCode == childSoCode).Total == childInvBefore &&
                       db.Invoices().First(i => i.Type == "SALE" && i.RefCode == directSoCode).Total == directInvBefore,
                    "Tổng tiền hóa đơn SALE của các đơn đã hoàn thành phải giữ nguyên 100%.");

                // 6. Thực hiện Bổ sung IMEI trên đơn đã hoàn thành 3 camera -> Kích hoạt cả 3 camera lên bảng Thiết bị & đồng bộ ngược về Đơn ký gửi cha
                var actCount = v7Orders.SupplementCompletedOrderImeis(
                    ownerId,
                    childSoId,
                    [
                        new V7OrderLineReport(childSo.Lines[0].Id, "869935000000101", "66A-501.15", ""),
                        new V7OrderLineReport(childSo.Lines[1].Id, "869935000000102", "66A-501.16", ""),
                        new V7OrderLineReport(childSo.Lines[2].Id, "869935000000103", "66A-501.17", "")
                    ],
                    DateTime.Today.ToString("yyyy-MM-dd"));
                Assert(actCount == 3, $"Bổ sung IMEI cho đơn 3 camera phải kích hoạt đủ 3 thiết bị (thực tế: {actCount}).");

                var childAfterSup = v7Orders.List().First(o => o.Id == childSoId);
                var parentAfterSup = v7Orders.List().First(o => o.Id == consumedKgId);
                Assert(!childAfterSup.HasMissingImei && childAfterSup.StatusDisplay == "Đã hoàn thành", "Đơn hoàn thành sau khi bổ sung đủ 3 IMEI phải hết trạng thái Chờ nhập IMEI.");
                Assert(parentAfterSup.Lines.All(l => !string.IsNullOrWhiteSpace(l.Imei)), "3 dòng INSTALLED của đơn ký gửi cha phải tự động nhận đủ 3 IMEI vừa bổ sung.");
                Assert(db.Devices().Count(d => d.ProductId == camProd.Id) == 3, "Bảng Thiết bị phải xuất hiện đúng 3 camera vừa bổ sung IMEI.");

                // 7. Nghiệm thu 1 dòng trên đơn ký gửi đang giữ (heldKg) với IMEI thực tế
                var consumeHeldRes = v7Orders.ConsumeConsignmentBatch(
                    actor: ownerId,
                    consignmentOrderId: heldKgId,
                    consumeItems: [new V7ConsignmentConsumeDraft(heldKg.Lines[0].Id, 1, "869935000000104", "66A-501.18", "", 650_000)]);
                Assert(consumeHeldRes.ConsumedCount == 1 && consumeHeldRes.RemainingHeldCount == 1 && db.Devices().Count(d => d.ProductId == camProd.Id) == 4,
                    "Nghiệm thu dòng ký gửi sau chuyển đổi IMEI phải kích hoạt thành công thiết bị thứ 4 và còn giữ 1 SP.");

                return $"Nâng cấp [{camSku}] Số lượng → IMEI chuẩn xác · Tách dòng SL=1 cho đơn hoàn thành & ký gửi · Bổ sung 3 IMEI kích hoạt ngay · 0 công nợ trùng.";
            });

            // =========================================================================
            // 11. BÁO CÁO TÀI CHÍNH TOÀN DIỆN: TRẢ LẠI HÀNG BÁN (2.2), XUẤT HỦY KHO, THUÊ XE, VOUCHER/ĐTGH/ĐIỂM/LÀM TRÒN & CHỐNG TRÙNG PHÍ TRẢ HÀNG
            // =========================================================================
            Step("11. Chuẩn hóa Báo cáo tài chính", "Trả lại hàng bán (TH7 → 2.2, -4, 8.1), Xuất hủy kho & Kiểm kê hao hụt, Thuê xe, Voucher/ĐTGH/Điểm/Làm tròn, bỏ Chi trả lương NV & chống trùng 100%", () =>
            {
                var curYear = DateTime.Today.Year;
                var curMonth = DateTime.Today.Month;

                // 1. Kiểm tra đã loại bỏ dòng trùng "Chi trả lương NV" và chỉ dùng "Lương nhân viên" + đủ 10 khoản thu/chi mới
                var baseStmt = db.FinancialIncomeStatement(curYear, curMonth);
                Assert(!baseStmt.Lines.Any(l => l.Label.Contains("Chi trả lương NV", StringComparison.OrdinalIgnoreCase)),
                    "Phải loại bỏ dòng trùng 'Chi trả lương NV' khỏi Báo cáo tài chính.");
                Assert(baseStmt.Lines.Any(l => l.Code == "EXP_LUONG" && l.Label == "Lương nhân viên"),
                    "Dòng 'Lương nhân viên' phải được giữ chuẩn trên Báo cáo tài chính.");

                var outCats = db.ExpenseCategories(includeInactive: true, direction: "OUT");
                var inCats = db.ExpenseCategories(includeInactive: true, direction: "IN");
                string[] requiredOutCodes = ["CHI_THUE_XE", "CHI_XUAT_HUY_HANG", "CHI_VOUCHER", "CHI_PHI_DTGH", "CHI_THANH_TOAN_DIEM", "CHI_LECH_TRON_NHAP", "CHI_LECH_TRON_BAN"];
                string[] requiredInCodes = ["THU_PHI_TRA_HANG", "THU_LECH_TRON_NHAP", "THU_LECH_TRON_BAN"];
                foreach (var oc in requiredOutCodes)
                    Assert(outCats.Any(c => c.Code == oc && c.IsActive), $"Thiếu khoản chi mặc định [{oc}] trong /expenses.");
                foreach (var ic in requiredInCodes)
                    Assert(inCats.Any(c => c.Code == ic && c.IsActive), $"Thiếu khoản thu mặc định [{ic}] trong /expenses.");

                long GetLineVal(Models.FinancialIncomeStatementVm s, string code) =>
                    s.Lines.FirstOrDefault(x => x.Code == code)?.TotalValue ?? 0L;

                var ret22Before = GetLineVal(baseStmt, "2.2");
                var cogs4Before = GetLineVal(baseStmt, "4");
                var fee81Before = GetLineVal(baseStmt, "8.1");
                var xuatHuyBefore = GetLineVal(baseStmt, "EXP_XUAT_HUY");

                // 2. Tạo 1 đơn TM7 hoàn thành đã thanh toán đủ (SL=2 × 500.000 = 1.000.000, giá vốn 300.000/cái) rồi lập Phiếu trả lại 1 cái có thu Phí trả hàng 50.000
                var retTestSku = productMaster.Save(ownerId, new ProductMaster.ProductDraft(
                    null, prodGroupId, "Thiết bị Test Trả hàng & Xuất hủy", "GOODS", "Cái", UsesImei: false, WarrantyMonths: 12, CustomSku: "SP_FIN_TEST", StandardPriceVnd: 500_000, RenewalPriceVnd: 0));
                var retTestProd = productMaster.Products().First(p => p.Sku == retTestSku);
                catalog.SetSupplierGroupPrice(ownerId, supGroupId, retTestProd.Id, 300_000, DateTime.Today);
                ops.MoveQuantity(ownerId, retTestProd.Id, wh1Id, loc1Id, 10, incoming: true, "Nhập 10 cái test BCTC", supplierId, 300_000);

                var paidTmOrdId = v7Orders.CreateMulti(
                    actor: ownerId,
                    customer: customerId,
                    items: [new V7OrderLineDraft(retTestProd.Id, 2, CustomUnitPrice: 500_000)],
                    address: "TP.HCM",
                    notes: "Đơn TM7 test trả lại hàng bán",
                    cod: false,
                    customerPhone: "0909111222",
                    installAt: null,
                    saleSource: "Trực tiếp",
                    contactName: "Khách Test Trả Hàng",
                    durationMonths: 12,
                    warehouseId: wh1Id,
                    partner: false,
                    installer: "",
                    installerEmployeeId: null,
                    deductStock: true,
                    orderKind: "COMMERCIAL",
                    completeImmediately: true);
                var paidTmOrd = v7Orders.List().First(o => o.Id == paidTmOrdId);
                var paidTmInv = db.Invoices().First(i => i.Type == "SALE" && i.RefCode == paidTmOrd.Code);
                db.PayInvoice(paidTmInv.Id, paidTmInv.Total, "BANK"); // Đã thanh toán đủ 1.000.000 ₫

                var afterSaleStmt = db.FinancialIncomeStatement(curYear, curMonth);
                var revAfterSale = GetLineVal(afterSaleStmt, "1");
                var cogsAfterSale = GetLineVal(afterSaleStmt, "4");
                Assert(cogsAfterSale == cogs4Before + 600_000, $"Giá vốn sau khi bán 2 SP (2×300k) phải tăng 600.000 (thực tế: {cogs4Before} -> {cogsAfterSale}).");

                // Lập Phiếu Trả lại 1 SP (Giá bán 500k, Phí trả hàng 50k, Nhập lại kho = true => Hoàn khách 450k qua PC CHI_KH_HOAN_TIEN)
                var retLine = paidTmOrd.Lines.Single();
                var retMsg = db.CreateSalesReturn(
                    orderId: paidTmOrd.Id,
                    orderLineId: retLine.Id,
                    returnQty: 1,
                    returnFeeVnd: 50_000,
                    restockToWarehouse: true,
                    targetWarehouseId: wh1Id,
                    refundMethod: "BANK",
                    reason: "Khách đổi ý trả lại 1 sản phẩm",
                    actorId: ownerId);
                var orderReturns = db.SalesReturnsForOrder(paidTmOrd.Id);
                Assert(orderReturns.Count == 1 && orderReturns[0].ReturnAmountVnd == 500_000 && orderReturns[0].ReturnFeeVnd == 50_000 && orderReturns[0].ReturnCogsVnd == 300_000,
                    $"Phiếu trả hàng TH7 chưa ghi đúng số liệu: {retMsg}");

                // Kiểm tra chống double dữ liệu: Giả sử nhân viên lập thêm 1 Phiếu Thu THU_PHI_TRA_HANG gắn cùng đơn paidTmOrd.Id hoặc mã TH7 -> Không được nhân đôi!
                var phiTraHangCatId = inCats.First(c => c.Code == "THU_PHI_TRA_HANG").Id;
                db.SaveExpenseVoucher(null, phiTraHangCatId, "CASH", 50_000, null, "Khách Test Trả Hàng", null, customerId, null, null, paidTmOrd.Id, null, orderReturns[0].ReturnCode, "Thu phí trả hàng trùng mã TH7", "IN");

                var afterRetStmt = db.FinancialIncomeStatement(curYear, curMonth);
                Assert(GetLineVal(afterRetStmt, "1") == revAfterSale, "Doanh thu gốc (1) phải giữ nguyên khi phát sinh trả hàng.");
                Assert(GetLineVal(afterRetStmt, "2.2") == ret22Before + 500_000,
                    $"Chỉ tiêu 2.2 phải đúng +500.000 ₫ (không bị cộng trùng phiếu chi hoàn tiền 450k): thực tế {GetLineVal(afterRetStmt, "2.2") - ret22Before:N0}.");
                Assert(GetLineVal(afterRetStmt, "4") == cogsAfterSale - 300_000,
                    $"Giá vốn (4) phải giảm đúng 300.000 ₫ khi nhập hoàn kho hàng bán trả lại: thực tế {GetLineVal(afterRetStmt, "4"):N0}.");
                Assert(GetLineVal(afterRetStmt, "8.1") == fee81Before + 50_000,
                    $"Phí trả hàng (8.1) phải đúng +50.000 ₫ (chống double với phiếu thu gắn cùng đơn/TH7): thực tế {GetLineVal(afterRetStmt, "8.1") - fee81Before:N0}.");

                // Nhưng nếu có 1 Phiếu Thu Phí trả hàng độc lập (không gắn đơn TH7) thì vẫn được ghi nhận bình thường
                db.SaveExpenseVoucher(null, phiTraHangCatId, "CASH", 30_000, null, "Khách lẻ đổi phụ kiện", null, null, null, null, null, null, "", "Phí đổi trả phụ kiện lẻ độc lập", "IN");
                var afterStandaloneFeeStmt = db.FinancialIncomeStatement(curYear, curMonth);
                Assert(GetLineVal(afterStandaloneFeeStmt, "8.1") == fee81Before + 80_000,
                    "Phiếu thu Phí trả hàng độc lập (chưa tính ở TH7) phải được cộng đúng +30.000 ₫.");

                // Đối soát kế toán sau khi hoàn kho hàng bán trả lại không được đẻ hóa đơn NCC ảo
                var invCntPreRecon = db.Invoices().Count;
                db.ActorId = 0;
                var (pr, sr, rr, srvr) = db.ReconcileAccountingData();
                db.ActorId = ownerId;
                Assert(pr == 0 && sr == 0 && rr == 0 && srvr == 0 && db.Invoices().Count == invCntPreRecon,
                    "Hoàn kho hàng bán trả lại không được sinh công nợ NCC trùng khi đối soát.");

                // 3. Kiểm tra Phiếu xuất hủy hàng hóa (XH7-...) + Hao hụt Kiểm kê kho (ApproveCount & ReopenCount) -> Chỉ tiêu Xuất hủy hàng hóa
                db.CreateStockWriteOff(wh1Id, retTestProd.Id, null, 2, null, "Hỏng mạch nguồn xuất hủy", ownerId);
                var afterManualScrapStmt = db.FinancialIncomeStatement(curYear, curMonth);
                Assert(GetLineVal(afterManualScrapStmt, "EXP_XUAT_HUY") == xuatHuyBefore + 600_000,
                    $"Xuất hủy 2 SP × 300k phải đẩy +600.000 ₫ vào Xuất hủy hàng hóa (thực tế: {GetLineVal(afterManualScrapStmt, "EXP_XUAT_HUY") - xuatHuyBefore:N0}).");

                // Kiểm kê kho thiếu 1 SP -> tự động cộng thêm 300.000 ₫ vào Xuất hủy hàng hóa; Mở khóa kiểm kê lại -> tự động hoàn tác 300.000 ₫
                var countId = ops.StartCount(ownerId, wh1Id, loc1Id, "Kiểm kê test hao hụt giá vốn BCTC", "QUANTITY", autoPopulate: true);
                var prodCountLine = ops.CountLines(ownerId, countId).First(l => l.ProductId == retTestProd.Id);
                ops.SetCountLine(ownerId, countId, retTestProd.Id, prodCountLine.Book - 1, "Thiếu 1 cái khi kiểm kê");
                ops.ApproveCount(ownerId, countId);

                var afterCountApproveStmt = db.FinancialIncomeStatement(curYear, curMonth);
                Assert(GetLineVal(afterCountApproveStmt, "EXP_XUAT_HUY") == xuatHuyBefore + 900_000,
                    $"Duyệt kiểm kê thiếu 1 SP (300k) phải nâng Xuất hủy hàng hóa lên +900.000 ₫ (thực tế: {GetLineVal(afterCountApproveStmt, "EXP_XUAT_HUY") - xuatHuyBefore:N0}).");

                ops.ReopenCount(ownerId, countId, "Mở lại kiểm tra đếm sót");
                var afterCountReopenStmt = db.FinancialIncomeStatement(curYear, curMonth);
                Assert(GetLineVal(afterCountReopenStmt, "EXP_XUAT_HUY") == xuatHuyBefore + 600_000,
                    "Khi Kế toán mở lại phiên kiểm kê, bút toán giá vốn hao hụt của phiên đó phải tự động hoàn tác.");

                // 4. Kiểm tra các khoản chi Thuê xe, Voucher, Phí trả ĐTGH, Thanh toán bằng điểm & Chênh lệch làm tròn nhập/bán
                db.SaveExpenseVoucher(null, outCats.First(c => c.Code == "CHI_THUE_XE").Id, "BANK", 450_000, null, "Nhà xe Minh Phát", null, null, null, null, null, null, "", "Thuê xe đi lắp tỉnh", "OUT");
                db.SaveExpenseVoucher(null, outCats.First(c => c.Code == "CHI_VOUCHER").Id, "CASH", 100_000, null, "KM Khách mới", null, customerId, null, null, null, null, "", "Tặng voucher lắp đặt", "OUT");
                db.SaveExpenseVoucher(null, outCats.First(c => c.Code == "CHI_PHI_DTGH").Id, "BANK", 75_000, null, "Viettel Post", null, null, null, null, null, null, "", "Phí trả ĐTGH đơn tỉnh", "OUT");
                db.SaveExpenseVoucher(null, outCats.First(c => c.Code == "CHI_THANH_TOAN_DIEM").Id, "CASH", 40_000, null, "Đổi điểm KH", null, customerId, null, null, null, null, "", "Quy đổi điểm thưởng", "OUT");
                db.SaveExpenseVoucher(null, outCats.First(c => c.Code == "CHI_LECH_TRON_NHAP").Id, "CASH", 500, null, "Làm tròn HĐ nhập", null, null, supplierId, null, null, null, "", "Lệch làm tròn nhập", "OUT");
                db.SaveExpenseVoucher(null, outCats.First(c => c.Code == "CHI_LECH_TRON_BAN").Id, "CASH", 300, null, "Làm tròn HĐ bán", null, customerId, null, null, null, null, "", "Lệch làm tròn bán", "OUT");
                db.SaveExpenseVoucher(null, inCats.First(c => c.Code == "THU_LECH_TRON_NHAP").Id, "CASH", 200, null, "Thu lệch tròn nhập", null, null, supplierId, null, null, null, "", "Thu làm tròn nhập", "IN");
                db.SaveExpenseVoucher(null, inCats.First(c => c.Code == "THU_LECH_TRON_BAN").Id, "CASH", 400, null, "Thu lệch tròn bán", null, customerId, null, null, null, null, "", "Thu làm tròn bán", "IN");

                var finalStmt = db.FinancialIncomeStatement(curYear, curMonth);
                Assert(GetLineVal(finalStmt, "EXP_THUE_XE") >= 450_000, "Khoản chi Thuê xe phải nhảy đúng vào dòng Thuê xe.");
                Assert(GetLineVal(finalStmt, "EXP_VOUCHER") >= 100_000, "Khoản chi Voucher phải nhảy đúng vào dòng Chi phí voucher.");
                Assert(GetLineVal(finalStmt, "EXP_DTGH") >= 75_000, "Khoản chi ĐTGH phải nhảy đúng vào dòng Phí trả ĐTGH.");
                Assert(GetLineVal(finalStmt, "EXP_DIEM") >= 40_000, "Khoản chi Điểm phải nhảy đúng vào dòng Giá trị thanh toán bằng điểm.");
                Assert(GetLineVal(finalStmt, "EXP_TRON_NHAP") >= 500 && GetLineVal(finalStmt, "EXP_TRON_BAN") >= 300, "Chênh lệch làm tròn nhập/bán (Chi) phải nhảy đúng dòng.");
                Assert(GetLineVal(finalStmt, "8.2") >= 200 && GetLineVal(finalStmt, "8.3") >= 400, "Chênh lệch làm tròn nhập/bán (Thu) phải nhảy đúng dòng 8.2 & 8.3.");

                // 5. Kiểm tra Sổ Đối soát Nhà cung cấp theo Tháng (GetSupplierReportLedger cho Dialog toàn màn hình trên /reports)
                var supLed = db.GetSupplierReportLedger(supplierId);
                Assert(supLed is not null && supLed.Months.Count >= 1 && supLed.AllPayables.Count >= 1,
                    "GetSupplierReportLedger phải trả về đầy đủ danh sách kỳ tháng và chứng từ phải trả của Nhà cung cấp.");
                Assert(supLed!.TotalPayableVnd == supLed.Months.Sum(m => m.IncurredTotalVnd)
                    && supLed.TotalPaidDebtVnd == supLed.Months.Sum(m => m.PaidForDebtInMonthVnd)
                    && supLed.TotalRemainingDebtVnd == supLed.TotalPayableVnd - supLed.TotalPaidDebtVnd
                    && supLed.Months[0].ClosingCumulativeDebtVnd == supLed.TotalRemainingDebtVnd
                    && supLed.AllPayables.All(p => p.Settlements.Sum(s => s.AmountVnd) == p.PaidVnd),
                    $"Đối soát NCC theo tháng phải cân đối 100%: Phải trả={supLed.TotalPayableVnd:N0}, Đã chi={supLed.TotalPaidDebtVnd:N0}, Dư nợ={supLed.TotalRemainingDebtVnd:N0}.");

                // 6. Kiểm tra Phương án 1 (+ Khai báo xe đã có sẵn IMEI): 100% KHÔNG trừ tồn kho, chặn IMEI đang IN_STOCK / CONSIGNED / TECHNICIAN & chặn SP không quản lý IMEI
                const string expectedStockBlockMsg = "Mã IMEI này đang thuộc Tồn kho / Đơn ký gửi của TNM. Vui lòng tạo Đơn lắp đặt (SO7) hoặc Nghiệm thu Đơn ký gửi (KG7) để trừ kho và ghi nhận doanh thu đúng quy trình.";
                var inStockTestUnit = db.Stock().First(s => s.Status == "IN_STOCK");
                var inStockProd = db.Products().First(p => p.Sku == inStockTestUnit.Sku);
                var stockBeforeManual = inStockProd.StockInHand;

                var blockedInStock = false;
                try
                {
                    db.CreateManualDeviceActivation(customerId, inStockProd.Id, inStockTestUnit.Imei, "51H-888.99", "Khách Test Chặn Kho", "0909000111",
                        DateTime.Today.ToString("yyyy-MM-dd"), DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), null, "XANHGPS", "ACTIVE");
                }
                catch (InvalidOperationException ex) when (ex.Message == expectedStockBlockMsg)
                {
                    blockedInStock = true;
                }
                Assert(blockedInStock, "Phải chặn không cho khai báo thủ công mã IMEI đang nằm trong Tồn kho TNM (IN_STOCK).");
                Assert(db.Products().First(p => p.Id == inStockProd.Id).StockInHand == stockBeforeManual, "Tồn kho phải giữ nguyên 100% sau khi chặn khai báo IMEI tồn kho.");

                // Chặn IMEI đang ở trạng thái Ký gửi (CONSIGNED) & Kỹ thuật giữ (TECHNICIAN)
                db.MoveStock(inStockTestUnit.Id, "CONSIGN_OUT", customerId);
                var blockedConsigned = false;
                try
                {
                    db.CreateManualDeviceActivation(customerId, inStockProd.Id, inStockTestUnit.Imei, "51H-888.99", "Khách Test Chặn Ký Gửi", "0909000111",
                        DateTime.Today.ToString("yyyy-MM-dd"), DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), null, "XANHGPS", "ACTIVE");
                }
                catch (InvalidOperationException ex) when (ex.Message == expectedStockBlockMsg)
                {
                    blockedConsigned = true;
                }
                Assert(blockedConsigned, "Phải chặn không cho khai báo thủ công mã IMEI đang thuộc Đơn ký gửi (CONSIGNED).");
                db.MoveStock(inStockTestUnit.Id, "CONSIGN_RETURN", wh1Id);

                var testTechId = db.Technicians().First().Id;
                db.MoveStock(inStockTestUnit.Id, "TECH_OUT", testTechId);
                var blockedTech = false;
                try
                {
                    db.CreateManualDeviceActivation(customerId, inStockProd.Id, inStockTestUnit.Imei, "51H-888.99", "Khách Test Chặn KT Giữ", "0909000111",
                        DateTime.Today.ToString("yyyy-MM-dd"), DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), null, "XANHGPS", "ACTIVE");
                }
                catch (InvalidOperationException ex) when (ex.Message == expectedStockBlockMsg)
                {
                    blockedTech = true;
                }
                Assert(blockedTech, "Phải chặn không cho khai báo thủ công mã IMEI đang do Kỹ thuật giữ (TECHNICIAN).");
                db.MoveStock(inStockTestUnit.Id, "TECH_RETURN", wh1Id);

                // Chặn sản phẩm không quản lý theo IMEI (is_serialized = 0)
                var blockedNonImeiProd = false;
                try
                {
                    db.CreateManualDeviceActivation(customerId, retTestProd.Id, "EXT-IMEI-NONSER", "51H-777.66", "Khách Test SP Số lượng", "0909000222",
                        DateTime.Today.ToString("yyyy-MM-dd"), DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), null, "SP_FIN_TEST", "ACTIVE");
                }
                catch (InvalidOperationException)
                {
                    blockedNonImeiProd = true;
                }
                Assert(blockedNonImeiProd, "Phải chặn khai báo thiết bị đối với sản phẩm không quản lý theo IMEI (is_serialized = 0).");

                // Khai báo hồ sơ xe cũ / thiết bị ngoài kho có sẵn IMEI -> Thành công & 100% KHÔNG trừ tồn kho
                var stockBeforeExt = db.Products().First(p => p.Id == inStockProd.Id).StockInHand;
                var extActId = db.CreateManualDeviceActivation(customerId, inStockProd.Id, "09B63EXT999X", "51H-999.68", "Chủ xe Hồ sơ cũ", "0909888777",
                    DateTime.Today.ToString("yyyy-MM-dd"), DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), null, "XANHGPS", "ACTIVE");
                var stockAfterExt = db.Products().First(p => p.Id == inStockProd.Id).StockInHand;
                Assert(extActId > 0 && stockAfterExt == stockBeforeExt && db.Devices().Any(d => d.ActivationId == extActId && d.Imei == "09B63EXT999X"),
                    $"Khai báo hồ sơ xe cũ ngoài kho phải thành công và không trừ tồn kho (Before={stockBeforeExt}, After={stockAfterExt}).");

                // 7. Kiểm tra Sổ Đối soát Khách hàng / Đại lý theo Tháng & Đơn hàng (GetCustomerReportLedger cho Dialog toàn màn hình trên /reports)
                var custLed = db.GetCustomerReportLedger(customerId);
                Assert(custLed is not null && custLed.Months.Count >= 1 && custLed.AllReceivables.Count >= 1 && custLed.AllOrders.Count >= 1,
                    "GetCustomerReportLedger phải trả về đầy đủ kỳ tháng, chứng từ phát sinh phải thu và danh sách đơn hàng tương ứng của Khách hàng.");
                Assert(custLed!.TotalIncurredVnd == custLed.Months.Sum(m => m.IncurredTotalVnd)
                    && custLed.TotalCollectedDebtVnd == custLed.Months.Sum(m => m.CollectedForDebtInMonthVnd)
                    && custLed.TotalRemainingDebtVnd == custLed.TotalIncurredVnd - custLed.TotalCollectedDebtVnd
                    && custLed.Months[0].ClosingCumulativeDebtVnd == custLed.TotalRemainingDebtVnd
                    && custLed.TotalOrderCount == custLed.Months.Sum(m => m.OrdersInMonth.Count)
                    && custLed.AllReceivables.All(r => r.Settlements.Sum(s => s.AmountVnd) == r.PaidVnd)
                    && custLed.TotalDirectOutRefundVnd >= 450_000,
                    $"Đối soát Khách hàng theo tháng & đơn hàng phải cân đối 100%: Phát sinh={custLed.TotalIncurredVnd:N0}, Đã thu={custLed.TotalCollectedDebtVnd:N0}, Dư nợ={custLed.TotalRemainingDebtVnd:N0}, Đơn={custLed.TotalOrderCount}, Hoàn chi={custLed.TotalDirectOutRefundVnd:N0}.");

                return "Đủ 100% luồng BCTC, Đối soát NCC & Khách hàng theo tháng + Đơn hàng & Khai báo xe có sẵn IMEI chuẩn ERP.";
            });
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore cleanup lock */ }
        }

        totalSw.Stop();
        var passed = steps.Count(s => s.Passed);
        var failed = steps.Count - passed;
        return new FlowTestReport(failed == 0, steps.Count, passed, failed, totalSw.ElapsedMilliseconds, steps);
    }
}
