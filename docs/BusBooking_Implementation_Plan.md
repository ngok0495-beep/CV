# Bus Booking – Implementation Plan

Bản 6.1 FINAL (theo giai đoạn) · Repository: ngok0495-beep/CV

**Đặc tả bắt buộc:** [BusBooking_Technical_Specification.md](BusBooking_Technical_Specification.md). Đọc cả hai file trước khi code. Các số mục được giữ nguyên từ Master Plan V6 để đối chiếu; các tham chiếu đến mục không có trong file này thuộc file Tech. Hai file thay thế Master Plan V6 nguyên khối và các phiên bản V1–V5.

## 0. Quy tắc thực hiện

**Quy tắc cho AI Agent:** Đọc cả hai tài liệu và source hiện tại trước khi code. Mục 4 và 10 trong file Tech là hợp đồng ownership/API đích ưu tiên; các route cũ trong phần role chỉ là luồng tham chiếu và phải được đối chiếu khi migration. Không tự tạo service thứ 16 hoặc đổi stack nếu chưa có ADR. Không đánh dấu task hoàn tất khi chưa chạy test. Trước mỗi phase, lập danh sách file thay đổi, dependency, migration và acceptance criteria; chỉ triển khai phase đã được duyệt.

A: MVP bắt buộc; B: kỹ thuật nâng cao bắt buộc trước phát hành portfolio; C: điểm cộng sau MVP. Các API, dữ liệu, công nghệ bổ sung và mốc tiến độ là đề xuất. Chỉ đánh dấu xong khi có bằng chứng nghiệm thu.

## 1. Phạm vi triển khai

Giữ nguyên phạm vi V6: 15 microservices nghiệp vụ và 1 API Gateway; 4 role Admin, User, Driver, Employee; GPS Simulation; Cloudflare Quick Tunnel miễn phí; mục tiêu 20 người dùng đồng thời. Kế hoạch triển khai theo giai đoạn, không ấn định thời gian; chỉ chuyển giai đoạn khi đạt tiêu chí nghiệm thu. Giai đoạn 0 phải xác minh source, schema, build và test thực tế trước khi đánh dấu tiến độ.

# 16. Implementation plan – theo giai đoạn

Không giới hạn số tuần; tiến độ phụ thuộc vào kết quả nghiệm thu và nhân sự. V1: 8 service (7 hiện có + Ticket); V2: thêm Fleet, Driver, Employee, Dispatch (12); V3: thêm Tracking, Reporting, Audit (15). Gateway dùng từ đầu. Phase 0 là nền tảng; V1 hoàn tất ở Phase 5, V2 ở Phase 10, V3 ở Phase 15. Các phase có thể thực hiện song song nếu dependency đã nghiệm thu và không xung đột hợp đồng. Không chuyển phase phụ thuộc khi phase trước chưa đạt nghiệm thu. Các chức năng vận hành đầy đủ ở V2; V1 có thể dùng snapshot danh mục và tài khoản thử nghiệm, không triển khai Workforce trung gian.

| Giai đoạn | Task / phụ thuộc | Deliverable và nghiệm thu |
|---|---|---|
| Phase 0 | P0 audit, Compose, ADR, Gateway | Build repo, inventory route/schema, OpenAPI, proto v1, HTTP/2 Compose, CI smoke test, Nginx ingress local |
| Phase 1 | Auth, User (P0) | Seed 4 role, refresh, reset, ownership test |
| Phase 2 | Catalog, Trip (Auth) | Tìm chuyến, giá, ghế snapshot, migration, gRPC Trip/Catalog |
| Phase 3 | Booking, hold (Trip) | 100 request tranh ghế, chỉ 1 hold hợp lệ; test RPC idempotency |
| Phase 4 | Payment, Saga, outbox (Booking) | Checkout sandbox, webhook trùng/muộn, bù trừ |
| Phase 5 | Ticket, Notification (Payment) | QR, phát hành idempotent, E2E V1 |

| Phase 6 | Fleet (Catalog) | CRUD xe, bảo trì, chuyển ownership xe/sơ đồ |
| Phase 7 | Driver, Employee (Auth) | Provisioning, giấy phép, ca trực, tenant policies |
| Phase 8 | Dispatch (Fleet, Driver, Trip) | Phân công chống chồng lịch; test concurrent và gRPC Fleet/Driver |
| Phase 9 | Driver dashboard (Dispatch) | Nhận chuyến, manifest, trạng thái, báo sự cố |
| Phase 10 | Employee dashboard (Ticket, Dispatch) | Bán tại quầy, check-in, chấm công; E2E V2 |
| Phase 11 | Tracking (Trip, Dispatch) | GPS Simulation bằng BackgroundService, SignalR, quyền truy cập theo chuyến |
| Phase 12 | Reporting (Payment, Ticket, Employee) | Projection, doanh thu và báo cáo ca đối soát |
| Phase 13 | Audit, Admin dashboard | Audit tập trung, lọc dữ liệu, truy vết correlation |
| Phase 14 | Hardening, fault/load test | Bảo mật, DLQ/replay, backup/restore, k6 20 VU, gRPC fault/contract test, kiểm tra cô lập port |
| Phase 15 | Release V3 | E2E 4 role, Cloudflare Quick Tunnel HTTPS, README, demo, CI/CD, kiểm tra SignalR qua tunnel |
| Phase 16 | Messaging observability (post-V3) | Internal outbox backlog, retry and broker error-queue diagnostics; synthetic poison/recovery gate; no public metrics route |
| Phase 17 | Audit coverage (post-V3) | Anonymous Auth failure and broker-worker activity audit, role-safe queries and replay tests |
| Phase 18 | Trace continuity (post-V3) | Correlation across selected REST, gRPC and broker paths with end-to-end trace verification |
| Phase 19 | Desktop web completion (post-V3) | Booking search, trip results, seat selection, sign-in dialog and Vietnamese display verified in a desktop browser; no deployment |
| Phase 20 | One-hour session and booking scroll (post-V3) | Absolute one-hour Auth session; desktop booking scrolls to the selected trip and passenger section |
| Phase 21 | Booking checkout handoff (post-V3) | One-click seat hold and local sandbox checkout; return status comes from Booking/Payment, with confirmed seats persisted by Trip |

Ghi chú triển khai Phase 5: Booking phục vụ `GetPayableBooking` và `GetBookingSnapshot` qua gRPC V1 riêng trong mạng nội bộ. Payment xác thực snapshot trước checkout; Ticket đối chiếu vé sau khi nhận `booking.confirmed`. [Audit Phase 5](audits/phase-5.md) đã chốt sau khi [CI run 47451609153](https://github.com/ngok0495-beep/CV/actions/runs/47451609153) pass toàn bộ E2E, replay và fault recovery.

Phase 0: không tự sửa hàng loạt source; audit Program.cs, csproj, schema, Compose và FE; chốt API contract, Auth/User và provisioning 4 role. Mỗi PR có migration, test và cập nhật checklist. Không đánh dấu hoàn thành dựa trên tài liệu này.

# 17. Checklist nghiệm thu và bàn giao

| Hạng mục     | Bằng chứng cần có                                  | Người làm / trạng thái   |
|--------------|----------------------------------------------------|--------------------------|
| A0 Auth/User | 4 role seed, test quyền chéo, refresh/revoke       | \_\_\_\_ / Chưa xác minh |
| AD1–7        | Admin tạo nhà xe, xe, chuyến, phân công; audit     | \_\_\_\_ / Chưa xác minh |
| US1–7        | E2E tìm chuyến đến nhận vé, hủy và hoàn tiền test  | \_\_\_\_ / Chưa xác minh |
| DR1–6        | Lịch tài xế, manifest, depart/complete, incident   | \_\_\_\_ / Chưa xác minh |
| EM1–7        | Bán vé hộ, check-in QR, báo cáo ca                 | \_\_\_\_ / Chưa xác minh |
| Concurrency  | Tranh ghế, check-in trùng, hủy/khởi hành đồng thời | \_\_\_\_ / Chưa xác minh |
| Resilience   | Worker crash, webhook trùng/muộn, service lỗi      | \_\_\_\_ / Chưa xác minh |
| Tracking | Mô phỏng, Driver pause/resume, restart, event trùng, authorization, nhãn Simulation | CI run 48572803431 pass |
| Reporting | Projection, replay, doanh thu, báo cáo ca, đối soát Payment và quyền role/operator | CI run 48582459037 pass |
| Audit, Admin dashboard | Log tập trung append-only, lọc correlation/actor/target, Redis cache fallback | CI run 48696049033 pass |
| Release      | CI xanh, backup/restore, dashboard, k6, README     | \_\_\_\_ / Chưa xác minh |

## 18.6. Backlog pattern theo giai đoạn

| Giai đoạn | Việc bổ sung | Điều kiện hoàn tất |
|---|---|---|
| Phase 0 | ADR pattern, RabbitMQ, contract, CI, architecture test | Compose broker + DB; xác minh package/licence; test boundary |
| Phase 1 | DI, middleware, policy, Auth outbox/User inbox | Provisioning idempotent; lỗi broker không mất account event |
| Phase 2–3 | Trip state/pricing, hold concurrency, Booking commands | Race test và trạng thái sai; không thanh toán trước hold |
| Phase 4 | Saga persistence, Payment adapter, outbox/inbox, reconciliation | Fault injection và compensation test |
| Phase 5 | Ticket/Notification consumers, QR idempotency | E2E V1, replay không trùng vé |
| Phase 6–8 | Fleet/Driver/Employee/Dispatch policies, events và concurrency | Không phân công chồng lịch, quyền tenant đúng |
| Phase 9–10 | Role dashboards, check-in state và shift | E2E V2, race check-in/depart |
| Phase 11 | Tracking simulation state/checkpoint, scheduled start tùy chọn | Manual start tự chạy, restart, event trùng, auto-start test |
| Phase 12–13 | CQRS Reporting, Audit, Redis Cache-Aside | Projection rebuild, đối soát, cache mất vẫn đúng |
| Phase 14–15 | DLQ, circuit breaker, load/fault tests, release | Bằng chứng thực tế, README/ADR, CI xanh |

## 18.7. Checklist pattern bổ sung

- [ ] Outbox và inbox transaction tests trên PostgreSQL/RabbitMQ thật.
- [ ] Saga lưu bền vững, compensation idempotent, recovery sau restart.
- [ ] State machine có bảng chuyển trạng thái và test nhánh sai.
- [ ] API idempotency, unique constraints, race test.
- [ ] Retry/timeout/circuit breaker, DLQ và replay audit.
- [ ] CQRS projection rebuild, đối soát và cache fallback.
- [ ] Architecture test, DI lifetime, provider adapter contract test.
- [ ] Simulation chạy backend, manual/scheduled start, quyền điều khiển, checkpoint.
- [ ] ADR nêu lý do cho mỗi pattern thực sự sử dụng; không tự thêm pattern ngoài phạm vi.

## 19.6. Acceptance criteria và backlog

| Giai đoạn | Task | Nghiệm thu |
|---|---|---|
| Phase 0 | Proto contracts, Kestrel HTTP/2, client DI, Compose private port | RPC mẫu chạy giữa hai container; không gọi được từ internet; CI compile proto |
| Phase 2–3 | Trip/Catalog/Booking RPC | Snapshot đúng, auth/scope đúng; deadline và cancellation test; chống double booking vẫn pass |
| Phase 4–5 | Payment/Ticket RPC | Không phát hành vé sai, webhook trùng và late payment vẫn đúng; không tạo mutation trùng khi retry |
| Phase 6–10 | Fleet/Driver/Employee/Dispatch RPC | Không phân công chồng lịch; quyền theo nhà xe; service lỗi không giả báo thành công |
| Phase 11–13 | Tracking access/recovery, tracing | GPS Simulation vẫn chạy theo thiết kế; trace xuyên REST → gRPC → broker/consumer |
| Phase 14–15 | Contract/fault/load test và README | Testcontainers chạy RPC thật qua HTTP/2, lỗi Unavailable/deadline, auth sai, proto compatibility; ghi latency thực đo |

- [ ] Kiểm thử consumer crash và RabbitMQ down: Outbox/Inbox vẫn đảm bảo hiệu ứng nghiệp vụ idempotent; gRPC không thay thế outbox.
- [ ] Kiểm thử deadline xảy ra sau commit: gửi lại cùng operationId không gây hiệu ứng thứ hai; đọc trạng thái phục hồi đúng.
- [ ] Kiểm thử token sai audience, service không được cấp scope, truy cập chéo operator.
- [ ] So sánh REST và gRPC trên cùng workload nội bộ, ghi payload, cấu hình máy, throughput, p95 và lỗi; không đặt số giả.
- [ ] README có sơ đồ ba kênh giao tiếp, contract version, hướng dẫn debug bằng grpcurl ở local và bằng chứng test. AI Agent audit source trước, triển khai từng phase, không tự chuyển toàn bộ REST sang gRPC.

## 20.4. Quy trình triển khai

1. Audit Compose hiện có; tạo compose.demo.yml (hoặc profile demo) và .env.example chỉ gồm placeholder. Cấu hình secret ngoài Git, tạo credential demo riêng, không dùng mật khẩu mặc định.
2. Chuẩn bị Dockerfile multi-stage cho service và Angular; Nginx config route allowlist; migration chạy có kiểm soát, seed idempotent với 4 role. CI chạy build/test/scan trước khi phát hành. Kiểm tra phiên bản .NET còn được hỗ trợ và tương thích package, đặc biệt MassTransit và giấy phép; không phát sinh chi phí không được duyệt.
3. Khởi động local, kiểm tra readiness, login, booking sandbox, QR, simulation và SignalR. Chỉ chạy tunnel khi các kiểm tra bảo mật và chức năng pass.

```powershell
# Ví dụ lệnh sau khi đã tạo compose.demo.yml và cấu hình môi trường
# (tên file/cổng là thiết kế đích, chưa có sẵn trong repo)
docker compose -f compose.demo.yml up -d --build
docker compose -f compose.demo.yml ps
# Cài cloudflared trên Windows nếu chưa có
winget install --id Cloudflare.cloudflared
# Mở tunnel sau khi Nginx tại localhost:8080 hoạt động
cloudflared tunnel --url http://localhost:8080
```

4. Cloudflared trả URL HTTPS dạng https://<random>.trycloudflare.com. Chia sẻ URL hiện hành khi demo; không ghi URL tạm thành production domain trong source. Quick Tunnel không có cam kết uptime, giới hạn 200 request đang xử lý đồng thời và không hỗ trợ SSE theo tài liệu nhà cung cấp; kiểm tra lại giới hạn trước demo. Không đồng nhất số request in-flight với số user.
5. Cấu hình callback/webhook sandbox theo URL hiện tại nếu provider cho phép; xác minh chữ ký, amount/currency, idempotency. Nếu provider yêu cầu URL cố định hoặc không truy cập được, dùng mock payment provider có chữ ký test và ghi rõ trong UI/README; không giả vờ đã tích hợp provider thật. Mailpit chỉ nội bộ; không mở mailbox ra internet. Không chia sẻ tài khoản Admin có quyền quản trị máy, chỉ role ứng dụng giới hạn trên dữ liệu demo; demo admin chỉ cấp cho người thử được phép.
6. Khi kết thúc demo, dừng tunnel trước; lưu báo cáo test, backup dữ liệu mẫu cần thiết. Reset dữ liệu theo quy trình quản trị nội bộ, không cung cấp endpoint reset công khai. Không auto-deploy trực tiếp vào máy cá nhân từ PR không tin cậy. CI có thể build image trên GitHub; máy cá nhân chủ động pull hoặc build sau khi duyệt, không cần mở SSH hay runner public.

## 20.6. Checklist bàn giao V6

- [x] Phase 0: audit Compose, network, port, Nginx và ADR D20–D22; .NET 10 LTS đã thay .NET 9; CI build/test/Compose đạt trên nhánh `phase0/dotnet10`. Bằng chứng tại `audits/phase-0.md` và [GitHub Actions run 47299084957](https://github.com/ngok0495-beep/CV/actions/runs/47299084957). Phase 1 chờ xác nhận riêng.
- [x] Phase 14: kiểm tra không thể truy cập DB, broker, gRPC, metrics, /internal và console từ public URL; test CSRF, authorization, rate limit và secret scan. Bằng chứng trong [audit Phase 14](audits/phase-14.md).
- [x] Phase 14: k6 20 VU trong 15 phút, test 100 request tranh ghế local, báo cáo tài nguyên và kết quả thật. Bằng chứng trong [audit Phase 14](audits/phase-14.md).
- [x] Phase 15: chạy tunnel, E2E 4 role qua HTTPS, SignalR WebSocket/reconnect, GPS Simulation và sandbox/mock webhook. Bằng chứng trong [audit Phase 15](audits/phase-15.md).
- [x] Phase 15: banner Demo Environment, dữ liệu giả, README hướng dẫn chạy/dừng tunnel, giới hạn uptime/URL, CI/CD, backup/restore, không đưa secret vào Git. Bằng chứng trong [audit Phase 15](audits/phase-15.md).
- [ ] Hai tài liệu Tech và Plan là bộ yêu cầu hiện hành; các bản V1–V5 không còn là kế hoạch hiện hành. Chỉ thay kiến trúc khi có ADR và được duyệt; không tự thêm service hoặc hosting trả phí.


## Tham chiếu kỹ thuật và nghiệm thu

- Phân quyền, chức năng bốn role, API, database ownership và migration: file Tech, mục 4–10.
- Yêu cầu bắt buộc, điểm cộng, xử lý sự cố, bảo mật, Definition of Done: file Tech, mục 11–15.
- Pattern và gRPC: file Tech, mục 18–19.
- Kiến trúc mạng, cấu hình demo và ngưỡng kiểm thử hiệu năng: file Tech, mục 20.1–20.3 và 20.5.

Nguồn lịch sử: Master Plan V6 FINAL, repository https://github.com/ngok0495-beep/CV. Tình trạng triển khai hiện tại được ghi ở phụ lục Phase 0 bên dưới và `audits/phase-0.md`.

## Phụ lục tiến độ Phase 0 (2026-12-04)

- Runtime: SDK .NET 10.0.404 (`global.json`), `net10.0`, ASP.NET Core/EF Core 10.0.15 và Npgsql 10.0.4 thay cho .NET 9 đã hết hỗ trợ. Tất cả service hiện có, shared, Gateway, proto và test project đã restore/build cục bộ. Không đổi schema hoặc xóa database/migration.
- Messaging: chốt MassTransit 8.5.12 Apache-2.0 cho `MassTransit.RabbitMQ` và `MassTransit.EntityFrameworkCore` theo D04. Project kiểm tra độc lập đã kết nối PostgreSQL/RabbitMQ và publish/consume message thử. Chưa tích hợp publisher nghiệp vụ, Saga hay outbox/inbox MassTransit vào service; các bài fault/idempotency thuộc phase triển khai tương ứng.
- Docker Compose: 12 container demo chạy trên .NET 10 với volume giữ nguyên; Nginx ingress, REST và gRPC mẫu đạt smoke/integration test cục bộ. Sau khi được phê duyệt commit/push, [GitHub Actions run 47299084957](https://github.com/ngok0495-beep/CV/actions/runs/47299084957) trên commit `5797839` đạt toàn bộ bước build/test/Compose và bài kiểm tra MassTransit v8 với PostgreSQL/RabbitMQ.
- Phase 0 đã đạt tiêu chí nghiệm thu, có bằng chứng chi tiết trong `audits/phase-0.md`. Không tự chuyển sang Phase 1. Các mục tiêu 15 microservices + Gateway, 4 role, SignalR, GPS Simulation, Cloudflare Tunnel miễn phí, 20 người dùng đồng thời và roadmap Phase 0–15 giữ nguyên; không đặt giới hạn số tuần.

## Phụ lục tiến độ Phase 1 (2026-12-04)

Người dùng đã xác nhận chuyển sang Phase 1 sau khi Phase 0 hoàn tất. Auth/User hiện có migration giữ dữ liệu, bốn role chuẩn, seed Admin nội bộ, cấp Driver/Employee bằng mật khẩu tạm, JWT 15 phút, refresh rotation/replay revocation, email verification/reset một lần và quyền sở hữu hồ sơ. Bài kiểm tra cục bộ và [GitHub Actions run 47331825930](https://github.com/ngok0495-beep/CV/actions/runs/47331825930) đã xác minh register, login, refresh, logout, khóa tài khoản, quyền chéo, token hết hạn/sai audience, Mailpit, và phục hồi account event khi User/RabbitMQ tạm dừng. Phase 1 đã đạt nghiệm thu; bằng chứng và giới hạn ở [`audits/phase-1.md`](audits/phase-1.md). Người dùng đã cho phép bắt đầu Phase 2; chưa triển khai Phase 3.

## Phụ lục tiến độ Phase 2 (đã nghiệm thu)

Catalog bổ sung version cho tuyến/xe và gRPC snapshot tuyến, xe, sơ đồ ghế. Trip bổ sung migration snapshot giữ dữ liệu cũ, tạo chuyến qua Admin, giá và ghế do server ghi trong một giao dịch, ràng buộc chống trùng lịch xe, tìm chuyến theo thành phố/ngày/số khách và worker bổ sung snapshot cho chuyến cũ. Bài kiểm tra cục bộ và [GitHub Actions run 47336494725](https://github.com/ngok0495-beep/CV/actions/runs/47336494725) đã xác minh các luồng này; [audit Phase 2](audits/phase-2.md) ghi bằng chứng chi tiết. Phase 2 đã đạt nghiệm thu. Phase 3 giữ ghế/Booking cần xác nhận riêng.

## Phụ lục tiến độ Phase 3 (đã nghiệm thu)

Sau khi người dùng xác nhận, Booking lưu trạng thái điều phối và idempotency key trong PostgreSQL; Trip sở hữu hold ghế 10 phút, dùng row lock và operation ID cho RPC HoldSeats, GetHoldStatus, ReleaseHold, CommitHold. Booking chỉ chuyển AWAITING_PAYMENT sau khi Trip trả hold hợp lệ. Worker ở cả hai service xử lý retry và hết hạn; migration giữ dữ liệu cũ. Bài kiểm tra cục bộ đã pass 100 request tranh một ghế, 20 request cùng idempotency key, 20 RPC cùng operation ID, nhả/chốt lặp và phục hồi khi Trip/Booking tạm dừng. Bằng chứng chi tiết ở [audit Phase 3](audits/phase-3.md). [GitHub Actions run 47376550577](https://github.com/ngok0495-beep/CV/actions/runs/47376550577) đã pass; Phase 3 đạt nghiệm thu. Người dùng đã ủy quyền tự động chuyển sang Phase 4.

## Phụ lục tiến độ Phase 4 (đã nghiệm thu)

Payment đã thêm hosted checkout sandbox, webhook chữ ký HMAC và bảng provider_events; Booking đã thêm inbox thanh toán, worker Saga và bù trừ refund khi hold hết hạn. Migration giữ dữ liệu cũ và không xóa volume. Bài kiểm tra cục bộ đã xác minh checkout idempotent, xác nhận ghế sau thanh toán, webhook sai chữ ký/trùng, và thanh toán muộn được hoàn đúng một lần. Fault test dừng Booking khi webhook đến đã pass; [GitHub Actions run 47381048059](https://github.com/ngok0495-beep/CV/actions/runs/47381048059) cũng pass trên nhánh `phase4/payment-saga`. [Audit Phase 4](audits/phase-4.md) là nguồn bằng chứng. Phase 5 chỉ bắt đầu khi Phase 4 đạt acceptance criteria.
## Phụ lục tiến độ Phase 5 (đã nghiệm thu)

Ticket database/service, QR SVG, inbox phát hành theo unique booking item và Notification job retry đã được triển khai. Bài thử cục bộ xác minh E2E đặt vé, thanh toán sandbox, phát hành một vé, replay 5 lần, chặn người khác đọc QR, và khôi phục gửi email khi Notification khởi động lại. Cutover RabbitMQ/MassTransit v8 cho business stream đã pass với broker outage, Ticket crash và replay. [CI run 47451609153](https://github.com/ngok0495-beep/CV/actions/runs/47451609153) đã pass; Phase 5/V1 hoàn tất. Xem [audit Phase 5](audits/phase-5.md).

## Phụ lục tiến độ Phase 6 (đã nghiệm thu)

Fleet database, API Admin và gRPC snapshot đã được triển khai. Catalog đóng ghi xe/sơ đồ, Fleet nhập ID cũ có checkpoint; Trip đọc Fleet cho chuyến mới và giữ snapshot ghế cũ. Kiểm thử cục bộ đã pass quyền Admin, ghế duy nhất, bảo trì chồng lịch, xe nghỉ và snapshot bất biến. [CI run 47455555365](https://github.com/ngok0495-beep/CV/actions/runs/47455555365) đã pass Phase 0–6; xem [audit Phase 6](audits/phase-6.md).

## Phase 7 implementation note (2026-12-05)

Driver and Employee are separate services and PostgreSQL owners. Auth provisioning and status events use its transactional outbox; staff services apply them through transactional inboxes with event-time ordering. Operators are assigned by Admin only after validation with Catalog. Driver eligibility checks account status and license expiry. Employee shifts enforce operator equality and a database exclusion constraint on overlaps. Staff routes validate the live Auth session. The private Driver eligibility endpoint is a Phase 8 dependency and must be extended with assignment time and availability checks there. See D27 and the Phase 7 audit. Phase 7 acceptance requires a green CI run.

## Phase 8 Dispatch implementation note (2026-12-05)

Dispatch owns trip assignments and reservation intervals in its own PostgreSQL database. Admin assignment uses Trip, Fleet and Driver private gRPC snapshots, validates one operator and requires an Idempotency-Key UUID. A PostgreSQL exclusion constraint prevents overlap for both DRIVER and VEHICLE resources, while a partial unique index permits one active assignment per Trip. Assignment insert, reservations, history and outbox event commit together. Driver eligibility checks Auth live status, license expiry and unavailability. The Driver assignment list verifies the session and filters by current operator. Phase 9 adds acceptance, decline and reassignment transitions. See D28 and the [Phase 8 audit](audits/phase-8.md); [CI run 47483373707](https://github.com/ngok0495-beep/CV/actions/runs/47483373707) accepted Phase 8.

## Phase 9 Driver implementation note (2026-12-05)

Dispatch now accepts or declines an own assignment under a row lock. Decline releases both reservations and permits replacement; completion from Trip also releases them through a durable inbox. Trip owns ordered, versioned Driver transitions and incident reports. Ticket owns the Admin-controlled boarding barrier used until Phase 10 Employee check-in is implemented. Ticket's minimal manifest projects passenger names from confirmed Booking events and exposes only seat, name and ticket status to the accepted Driver. The Angular Driver dashboard uses authenticated Gateway routes. See [D29](decisions/D29-driver-trip-lifecycle.md) and [Phase 9 audit](audits/phase-9.md). [CI run 47486505744](https://github.com/ngok0495-beep/CV/actions/runs/47486505744) accepted Phase 9.

## Phase 10 Employee implementation note (2026-12-05)

Employee owns shift attendance and current-operator scope. Booking uses the existing hold, server price, sandbox Payment and Ticket issuance flow for counter sales while recording both customer and Employee creator. Ticket owns the open/close boarding barrier and one-effect QR check-in under row locks. A cancellation request records `PENDING_REVIEW` without issuing a refund or changing booking state. The Employee dashboard exposes shifts, counter sales, boarding, check-in and a scoped operational shift report. See [D30](decisions/D30-employee-counter-and-checkin.md) and [Phase 10 audit](audits/phase-10.md). [CI run 47508603083](https://github.com/ngok0495-beep/CV/actions/runs/47508603083) passed full Phase 0–10 regression on source commit `316ad73`; Phase 10 is accepted. The user resumed Phase 11 on 2026-12-05.

## Phase 11 Tracking implementation note (2026-12-06)

Tracking owns simulated route/session/location data in its own logical PostgreSQL database. Trip departure/completion is delivered to Tracking via RabbitMQ/MassTransit and a transactional inbox; existing HTTP outbox consumers continue to receive the same event with independent delivery checkpoints. Driver controls pause/resume; Admin controls start/stop and reads role-tagged activity logs. User needs a verified issued ticket, Driver an accepted assignment, Employee the current operator, and all roles a live Auth session. Default fake-GPS route uses 60 points at three-second ticks and SignalR; an optional Google Routes key supplies road distance/polyline without traffic data. Local E2E, broker outage/recovery, restart and measured SignalR latency passed. See [D31](decisions/D31-tracking-simulation.md) and [Phase 11 audit](audits/phase-11.md). [CI run 48572803431](https://github.com/ngok0495-beep/CV/actions/runs/48572803431) passed Phase 0–11; Phase 11 is accepted.

## Phase 12 Reporting implementation note (2026-12-10)

Reporting owns a separate projection database. RabbitMQ/MassTransit and a private source outbox feed supply current and historical Booking, Payment, Ticket and Employee events; an inbox and normalized event ledger make replay and rebuild idempotent. Payment's private aggregate is the independent reconciliation source. Admin revenue/trip/reconciliation, Employee shift and Driver statistics routes enforce role, live session and operator scope. The Employee view uses the projected shift report. The existing demo volume was preserved while adding only `reporting_db`. Local rebuild, Payment outage and role tests passed; [CI run 48582459037](https://github.com/ngok0495-beep/CV/actions/runs/48582459037) passed Phase 0–12 on source commit `1acf1e4`. See [D32](decisions/D32-reporting-projections.md) and [Phase 12 audit](audits/phase-12.md). Phase 12 is accepted; Admin dashboard, central Audit and Redis cache-aside remain in Phase 13.

## Phase 13 Audit and Admin dashboard implementation note (2026-12-11)

Audit is the fifteenth service and owns an append-only `audit_db`. Gateway supplies a correlation UUID. Authenticated HTTP activity enters a source-local durable outbox; a dedicated publisher sends metadata-only events to Audit's private inbox without blocking business outbox delivery. Admin can filter by time, actor, target, role, source and correlation; the Admin UI combines Audit with Reporting reports. Reporting trip statistics use a projection-versioned Redis cache and return PostgreSQL results when Redis is unavailable. Local four-role, append-only, outage/replay and cache-fallback tests passed. [CI run 48696049033](https://github.com/ngok0495-beep/CV/actions/runs/48696049033) passed Phase 0–13 on source commit `1271054`. See [D33](decisions/D33-audit-and-report-cache.md) and [Phase 13 audit](audits/phase-13.md). Phase 13 is accepted; anonymous login and asynchronous tracing, load/fault hardening and backup/restore remain Phase 14 scope.

## Phase 14 hardening implementation note (2026-12-12)

The public ingress and Docker port isolation, Auth security probes, finite broker poison retries and corrected replay, isolated PostgreSQL backup/restore, Booking gRPC deadline/outage checks, and the 100-request seat race passed. Local k6 ran 20 VU for 15 minutes at 19.91 requests/second with 17,960 successful HTTP requests, 0 errors, search p95 6.72 ms and seat-read p95 5.78 ms. A separate 20-seat hold burst passed with local p95 459.08 ms. The Gateway ceiling was tuned to 1,800/minute after an initial concurrent-probe run reached the old 1,200/minute ceiling. [CI run 48956364311](https://github.com/ngok0495-beep/CV/actions/runs/48956364311) passed the full Phase 0–14 regression on source commit `a8750f6`. See [D34](decisions/D34-phase14-hardening.md), [backup/restore runbook](runbooks/backup-restore.md) and [Phase 14 audit](audits/phase-14.md). Anonymous login/worker Audit, cross-gRPC/broker correlation and circuit/consumer retry telemetry remain follow-ups before a production release; tunnel HTTPS and four-role E2E remain Phase 15.

## Phase 15 V3 demo release implementation note (2026-12-12)

The temporary Cloudflare Quick Tunnel served the Angular demo over HTTPS without publishing a backend port. Four-role E2E, synthetic booking and QR, signed mock webhook, Driver-only simulated tracking pause/resume, WebSocket reconnect and a 20-connection broadcast passed through the tunnel. Reconnect delivery lag was at most 84 ms; 20 authorized WebSockets received one tick with maximum lag 188 ms. Auth now issues Secure/HttpOnly/SameSite=Strict refresh cookies only for HTTPS, and Nginx redacts query strings from access logs. The Demo Environment banner, [release runbook](runbooks/demo-release.md), [D35](decisions/D35-demo-release-boundary.md) and [Phase 15 audit](audits/phase-15.md) complete the handoff. [CI run 48959665667](https://github.com/ngok0495-beep/CV/actions/runs/48959665667) passed full Phase 0–15 regression on source commit `95433a8`. CI does not auto-deploy to the local host. This is a synthetic-data demo, not a production release; remaining production hardening is recorded in the audit.

## Phase 16 messaging observability implementation note (2026-12-13)

The internal messaging diagnostics endpoint reports outbox backlog/retry and consumer failure/duplicate counters plus RabbitMQ error-queue depth, without message payloads. Its query follows the publisher claim conditions, so previously delivered historical events are excluded. The synthetic poison test measured six failed attempts and one error-queue message, followed by corrected replay. [CI run 49062073369](https://github.com/ngok0495-beep/CV/actions/runs/49062073369) passed full regression on source commit `b66da13`. See [Phase 16 audit](audits/phase-16.md). Phase 16 is accepted; Phase 17 covers remaining Audit and trace work.

## Phase 17 Audit coverage implementation note (2026-12-13)

Auth now audits anonymous failed logins without storing submitted credentials or email. The broker consumer queues a `SYSTEM` Audit event in the business inbox transaction; replay with the same event ID does not duplicate it. Admin can filter these roles and actor ID zero. [CI run 49063458186](https://github.com/ngok0495-beep/CV/actions/runs/49063458186) passed full regression on source commit `cc0775e`. See [Phase 17 audit](audits/phase-17.md). Phase 17 is accepted; Phase 18 covers HTTP, gRPC and broker trace continuity.

Phase 18 verified one selected Booking REST → Trip gRPC → Booking outbox → RabbitMQ → Reporting Audit trace, including a single public correlation response header. The .NET 10 Release build, architecture tests, demo Compose validation and synthetic end-to-end test passed locally. [CI run 49768049260](https://github.com/ngok0495-beep/CV/actions/runs/49768049260) passed the full regression and Phase 18 gate on source commit `ad7a637`. See [Phase 18 audit](audits/phase-18.md). Phase 19 was subsequently added for desktop web completion at the user's request.

Phase 19 finalizes the desktop booking UI without changing service contracts or databases. The existing six local UI edits were reviewed and checked in a desktop browser; Angular now uses `vi-VN` formatting for prices and dates, and selected seats remain visibly selected on hover. The local build, four browser tests, a synthetic desktop booking flow and four-role dashboard checks passed. [CI run 49975881873](https://github.com/ngok0495-beep/CV/actions/runs/49975881873) passed the full regression on source commit `c6d744d`. See [Phase 19 audit](audits/phase-19.md). No deployment is part of this phase.

Phase 20 sets the Auth access token and refresh family to an absolute one-hour deadline, including existing families by checking their original creation time. The Angular desktop page retains the token and original deadline in same-tab session storage so F5 can restore a validated account, clears the session at expiry or logout, and scrolls to the selected trip's seat and passenger section after loading seats. See [Phase 20 audit](audits/phase-20.md). No external deployment is part of this phase.

Phase 21 completes the local desktop checkout handoff: **Đặt ghế** reserves seats and opens the existing hosted mock sandbox in the same tab; the sandbox returns to the booking page, which reads Booking/Payment state before reporting confirmation. The hold has a 10-minute maximum, and Trip persists `BOOKED` only after Payment succeeds and Booking commits the hold. This phase does not claim a live Stripe or VNPay integration; the demo has no provider test credentials or webhook delivery path. See [Phase 21 audit](audits/phase-21.md).

### .NET 10 cross-phase servicing (2026-12-10)

Current source for Phase 0–11 uses `net10.0` in all 21 C# projects, SDK 10.0.405 in `global.json`, CI and 18 .NET Dockerfiles, and runtime 10.0.16 in service/probe images. `scripts/check-dotnet10.mjs` enforces these versions. This supersedes the Phase 0 version numbers above while preserving the historical audit. Solution, Gateway and standalone probe builds passed under SDK 10.0.405; the updated local demo runs ASP.NET Core/.NET 10.0.16.
