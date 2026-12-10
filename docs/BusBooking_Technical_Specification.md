# Bus Booking – Technical Requirements & Architecture

Bản 6.0 FINAL (tách tài liệu) · Repository: ngok0495-beep/CV

**Tài liệu đồng hành:** [BusBooking_Implementation_Plan.md](BusBooking_Implementation_Plan.md). Hai file cùng thay thế Master Plan V6 nguyên khối và các phiên bản cũ. File Tech quy định kiến trúc, công nghệ, nghiệp vụ, hợp đồng kỹ thuật và tiêu chí nghiệm thu; file Plan quy định thứ tự triển khai, backlog và bàn giao. Giữ nguyên số mục V6 để không làm sai tham chiếu.

Đặc tả kỹ thuật cho hệ thống đặt vé xe bus/xe khách trực tuyến và vận hành nhà xe. Phạm vi: 15 microservices nghiệp vụ + API Gateway.

## 0. Cách đọc tài liệu

**Quy tắc cho AI Agent:** Đọc cả file Tech, file Plan và source hiện tại trước khi code. Mục 4 và 10 là hợp đồng ownership/API đích ưu tiên; các route cũ trong phần role chỉ là luồng tham chiếu và phải được đối chiếu khi migration. Không tự tạo service thứ 16 hoặc đổi stack nếu chưa có ADR. Không đánh dấu task hoàn tất khi chưa chạy test. Trước mỗi phase, lập danh sách file thay đổi, dependency, migration và acceptance criteria; chỉ triển khai phase đã được duyệt.

A: MVP bắt buộc; B: kỹ thuật nâng cao bắt buộc trước phát hành portfolio; C: điểm cộng sau MVP. Các API, dữ liệu, công nghệ bổ sung và mốc tiến độ là đề xuất. Chỉ đánh dấu xong khi có bằng chứng nghiệm thu.

## 1. Hiện trạng và phạm vi

Hiện trạng kế thừa từ lần kiểm tra README, cây thư mục và docker-compose.yml ngày 03/12/2026. Chưa xác minh toàn bộ mã nguồn, build, schema hay kết quả test; giai đoạn 0 phải kiểm tra lại.

Repo đã có nền tảng API, database riêng và đồng bộ tham chiếu. Theo README, giao diện đăng nhập và tìm chuyến đã được mô tả; chưa có quy trình giữ ghế, hết hạn đặt vé và xác nhận thanh toán hoàn chỉnh.

JWT hiện được mô tả có hạn một giờ, logout chỉ xóa token phía trình duyệt. CRUD nội bộ dùng API key; cần bổ sung nghiệp vụ theo quyền người dùng. Compose hiện mở cổng các API và PostgreSQL ra host, có giá trị cấu hình mặc định cho local; production cần tách cấu hình và cô lập mạng.

Admin quản trị toàn hệ thống; User là hành khách; Driver là tài xế được giao chuyến; Employee là nhân viên thuộc nhà xe. Một tài khoản có một role nghiệp vụ trong MVP; không tự đăng ký tài khoản nội bộ.

| Role     | Mục tiêu MVP                                         | Service chính                             |
|----------|------------------------------------------------------|-------------------------------------------|
| Admin    | Quản lý nhà xe, nhân sự, xe, tuyến, chuyến; báo cáo  | Auth, Driver, Employee, Catalog, Fleet, Dispatch, Trip, Reporting, Audit |
| User     | Tìm chuyến, giữ ghế, thanh toán test, nhận vé        | Trip, Booking, Payment, Ticket            |
| Driver   | Xem lịch được giao, danh sách khách, cập nhật chuyến | Driver, Dispatch, Trip, Ticket, Tracking  |
| Employee | Bán vé tại quầy, check-in, điều phối theo nhà xe     | Trip, Booking, Payment, Ticket            |

Ngoài V1: vận hành nhân sự đầy đủ (V2), mô phỏng hành trình và báo cáo nâng cao (V3), tiền thật, ứng dụng native, tích hợp nhà xe thật, Kubernetes. Tiền thật, tích hợp nhà xe thật, GPS thật, quyền truy cập vị trí thiết bị và PostGIS nằm ngoài toàn bộ phạm vi demo.

# 2. Kiến trúc microservices

Giữ 7 service hiện có; thêm Fleet, Driver, Employee, Dispatch, Ticket, Tracking, Reporting, Audit và YARP Gateway. Database riêng, không truy cập bảng của service khác.

| Service      | API / DB port | Trách nhiệm hiện tại theo README  |
|--------------|---------------|-----------------------------------|
| Auth         | 3001 / 5433   | Identity, đăng ký, JWT            |
| User         | 3007 / 5439   | Hồ sơ người dùng                  |
| Catalog      | 3002 / 5434   | Nhà xe, bến, tuyến, xe, sơ đồ ghế |
| Trip         | 3003 / 5435   | Chuyến, ghế chuyến                |
| Booking      | 3004 / 5436   | Đặt vé, chi tiết vé               |
| Payment      | 3005 / 5437   | Thanh toán, hoàn tiền             |
| Notification | 3006 / 5438   | Email/SMS                         |

| Fleet | 3008 / nội bộ | Phương tiện, sơ đồ ghế, bảo trì |
| Driver | 3009 / nội bộ | Hồ sơ tài xế, giấy phép, lịch khả dụng |
| Employee | 3010 / nội bộ | Hồ sơ nhân viên, ca làm, chấm công |
| Dispatch | 3011 / nội bộ | Phân công xe và tài xế, chống trùng lịch |
| Ticket | 3012 / nội bộ | Phát hành vé, QR, boarding, check-in |
| Tracking | 3013 / nội bộ | Mô phỏng hành trình, phiên theo dõi chuyến |
| Reporting | 3014 / nội bộ | Projection doanh thu, thống kê |
| Audit | 3015 / nội bộ | Nhật ký tập trung, truy vấn kiểm toán |
| API Gateway | 8080 / không DB | YARP, routing, rate limit |

Port mới chỉ là đề xuất; kiểm tra xung đột Compose. Demo chỉ công khai Nginx qua Cloudflare Tunnel HTTPS; Nginx phục vụ frontend và chuyển các route được phép đến Gateway. Database và API nội bộ nằm trong private network. Một PostgreSQL instance chứa 15 database logic với user riêng; không cần 15 máy chủ.

## 2.1. Công nghệ cần sử dụng

| Hạng mục         | Công nghệ / mục đích                                                                             | Mức       |
|------------------|--------------------------------------------------------------------------------------------------|-----------|
| Backend          | ASP.NET Core Web API, C#, EF Core, Npgsql; giữ tương thích repo; đánh giá nâng cấp .NET LTS      | Bắt buộc  |
| Frontend         | Giữ FE hiện có; đề xuất Angular + TypeScript, Reactive Forms, Router/Guards nếu cần tái cấu trúc | Đề xuất   |
| Database         | PostgreSQL 16, migrations, UUID, transaction, index, unique constraint                           | Bắt buộc  |
| Auth             | ASP.NET Core Identity, JWT Bearer, policy-based authorization, refresh token rotation            | Bắt buộc  |
| Gateway          | YARP; một cửa vào FE, định tuyến API                                          | Đề xuất   |
| Tích hợp         | HttpClientFactory, timeout, retry giới hạn; RabbitMQ/MassTransit + outbox/inbox        | Bắt buộc  |
| Internal RPC | ASP.NET Core gRPC, Protocol Buffers, HTTP/2, Grpc.Net.ClientFactory, Grpc.Tools | Bắt buộc từ V1 |
| Payment          | Provider interface, hosted checkout sandbox, webhook signature, reconciliation                   | Bắt buộc  |
| Notification     | SMTP/Mailpit local, email job nền; QR vé bằng thư viện QR phù hợp                                | Bắt buộc  |
| DevOps           | Docker Compose, Nginx, Cloudflared/Quick Tunnel, GitHub Actions, GHCR tùy chọn, HTTPS, secret config                                             | Bắt buộc  |
| Testing          | xUnit, Testcontainers PostgreSQL, Playwright, k6                                                 | Bắt buộc  |
| Monitoring       | OpenTelemetry, structured logs, Prometheus/Grafana                                               | Nâng cao  |
| Cache / realtime | Redis cache dữ liệu đọc; SignalR cập nhật ghế hoặc polling trước                                 | Điểm cộng |

RabbitMQ/MassTransit và outbox/inbox là stack mục tiêu bắt buộc từ V1; audit phiên bản, giấy phép và tương thích trước khi chọn package. REST dùng cho frontend và webhook; gRPC dùng cho giao tiếp đồng bộ nội bộ có hợp đồng rõ từ V1 (mục 19). RabbitMQ giữ vai trò giao tiếp bất đồng bộ bền vững. Redis và SignalR không là nguồn sự thật của ghế.

# 3. Quyết định kỹ thuật và ADR

Mỗi ADR trong docs/decisions/ nêu lựa chọn, hai phương án thay thế, đánh đổi và điều kiện thay đổi.

| ID  | Quyết định                                   | Lý do / câu hỏi nghiên cứu                                          |
|-----|----------------------------------------------|---------------------------------------------------------------------|
| D1  | 15 microservices + Gateway (7 hiện có, 8 mới) | Học ranh giới nghiệp vụ; khi nào modular monolith tốt hơn?          |
| D2  | PostgreSQL 16, database per service          | Không join xuyên DB; so với shared DB và schema riêng.              |
| D3  | ASP.NET Core, Identity, Npgsql               | Giữ stack hiện có; đánh giá nâng cấp .NET LTS trước production.     |
| D4  | RabbitMQ + MassTransit + transactional outbox/inbox            | gRPC cho RPC nội bộ; REST cho client; broker cho sự kiện và lệnh bất đồng bộ bền vững.                |
| D5  | Trip sở hữu tồn kho ghế                      | Transaction và row lock thay vì Redis làm nguồn sự thật.            |
| D6  | Booking điều phối Saga                       | So sánh orchestration, choreography, distributed transaction.       |
| D7  | JWT ngắn hạn + refresh rotation              | So sánh session server và JWT dài hạn; thu hồi phiên.               |
| D8  | Gateway/BFF làm cửa vào                      | Tách tổng hợp tìm chuyến khỏi Auth dần; kiểm tra quyền tại service. |
| D9  | Hosted checkout sandbox                      | Không nhận dữ liệu thẻ; webhook xác minh, đối soát.                 |
| D10 | Docker Compose, một máy                      | Không HA cấp máy; đo tài nguyên trước khi mở rộng.                  |
| D11 | Redis tùy chọn sau đo tải                    | Chỉ cache dữ liệu tái tạo được; không giữ ghế duy nhất ở cache.     |
| D12 | Email qua job nền                            | Không để lỗi gửi thư làm hỏng booking.                              |

D13: Driver và Employee tách vòng đời nhân sự; Dispatch sở hữu phân công. D14: Reporting dùng projection có thể trễ và phải đối soát. D15: Ticket sở hữu vé/check-in; Trip sở hữu ghế. D16: Tracking mô phỏng hành trình từ tọa độ định sẵn, không thu vị trí cá nhân; PostgreSQL thường đủ cho demo. D17: Audit tập trung sự kiện nghiệp vụ, không thay thế outbox tại nguồn. D18: Fleet sở hữu phương tiện, Catalog chỉ sở hữu danh mục tuyến/bến/nhà xe.

D19: gRPC unary cho truy vấn và lệnh đồng bộ nội bộ cần phản hồi ngay; REST công khai và RabbitMQ cho Saga/sự kiện. Xem mục 19.

D20: Local self-hosting + Cloudflare Quick Tunnel, Nginx làm ingress duy nhất. D21: 20 người dùng đồng thời là mục tiêu demo; kiểm thử bằng k6. D22: Không thuê hosting, một instance/service, một PostgreSQL instance và 15 database logic; không Kubernetes, Coolify, autoscaling hoặc HA đa máy. Xem mục 20.

# 4. Dữ liệu và ranh giới service

| Service | Database/tables đề xuất | Nguồn sự thật |
|---|---|---|
| Auth | accounts, roles, refresh_sessions, email_tokens, outbox | Tài khoản, quyền, phiên |
| User | customer_profiles, contact_preferences | Hồ sơ hành khách |
| Catalog | operators, routes, route_stops, stations | Nhà xe, tuyến và bến |
| Fleet | vehicles, vehicle_types, seat_layouts, maintenance_records | Xe, sơ đồ ghế, bảo trì |
| Driver | drivers, driving_licenses, driver_availabilities | Tài xế, giấy phép, khả dụng |
| Employee | employees, shifts, attendances | Nhân viên, ca, chấm công |
| Dispatch | trip_assignments, resource_reservations, assignment_history | Phân công, chống trùng lịch xe/tài xế |
| Trip | trips, trip_seats, seat_holds, trip_status_history, incidents | Chuyến, giá, tồn kho ghế |
| Booking | bookings, booking_items, saga_states, idempotency_keys | Đơn đặt vé và điều phối giao dịch |
| Payment | payments, refunds, provider_events | Thanh toán, hoàn tiền |
| Ticket | tickets, boarding_sessions, checkin_records | Vé, boarding, check-in |
| Tracking | route_waypoints, tracking_sessions, vehicle_locations, simulation_configs | Vị trí mô phỏng chuyến |
| Notification | delivery_jobs, delivery_attempts, templates | Gửi thông báo |
| Reporting | revenue_projection, trip_statistics, shift_reports | Báo cáo dẫn xuất |
| Audit | audit_events, security_events | Nhật ký tập trung |

Mọi service có migration riêng, UUID, UTC, index theo truy vấn; tiền VND dùng số nguyên hoặc numeric chính xác. Không có khóa ngoại xuyên database. Service phát sự kiện dùng outbox; bên nhận dùng inbox unique(event_id). Các bảng trên là thiết kế đề xuất, không phải schema đã audit.

Trip lưu snapshot xe/sơ đồ ghế và giá khi mở bán; Fleet không sửa trực tiếp ghế chuyến. Dispatch đặt lịch tài nguyên bằng transaction và ràng buộc khoảng thời gian không chồng lấn; Trip chỉ mở bán khi phân công hợp lệ. Booking sở hữu đơn, Ticket sở hữu vé phát hành. Không dùng Redis làm nguồn sự thật cho ghế hoặc thanh toán.

Event envelope: eventId, type, schemaVersion, aggregateId, aggregateVersion, occurredAt, correlationId, causationId, operatorId (nếu có). Consumer chống trùng, không ghi đè phiên bản mới bằng sự kiện cũ; lưu DLQ và hỗ trợ replay. Không giả định exactly-once delivery.

# 5. Phân quyền dùng chung – A0

Auth sở hữu tài khoản, mật khẩu, role và phiên. User sở hữu hồ sơ hành khách. Driver và Employee sở hữu hồ sơ nhân sự, operatorId và trạng thái; Employee sở hữu ca trực. Dispatch sở hữu phân công tài xế; không lấy operatorId hoặc driverId do client cung cấp làm bằng chứng quyền hạn.

| Thao tác                 | Admin          | User          | Driver               | Employee        |
|--------------------------|----------------|---------------|----------------------|-----------------|
| Quản lý tài khoản nội bộ | Toàn hệ thống  | Không         | Không                | Không           |
| Quản lý danh mục/chuyến  | Toàn hệ thống  | Đọc công khai | Đọc chuyến được giao | Đọc nhà xe      |
| Đặt vé                   | Không mặc định | Vé của mình   | Không                | Tại quầy nhà xe |
| Xem danh sách khách      | Có kiểm soát   | Không         | Chuyến được giao     | Nhà xe          |
| Check-in                 | Giám sát       | Không         | Chỉ xem              | Chuyến nhà xe   |
| Phân công tài xế         | Có             | Không         | Không                | Đề xuất V2      |
| Cập nhật chuyến          | Giám sát       | Không         | Chuyến được giao     | Không mặc định  |
| Báo cáo doanh thu        | Toàn hệ thống  | Không         | Không                | Ca/nhà xe       |

## Các việc triển khai A0

A0.1 Seed role và admin bằng lệnh nội bộ; đăng ký công khai chỉ tạo User. Admin tạo Driver/Employee bằng lời mời hoặc mật khẩu tạm phải đổi. A0.2 JWT gồm sub, role, issuer, audience; access token ngắn hạn, refresh lưu hash và thu hồi khi khóa tài khoản. A0.3 Policy theo role + ownership + operator scope; kiểm tra trạng thái tài khoản đối với thao tác nhạy cảm. A0.4 Audit actor, action, target, timestamp và correlation ID; không log secret.

Nghiệm thu: User tự gửi role ADMIN bị bỏ qua hoặc từ chối; Employee nhà xe A không xem dữ liệu B; Driver không xem chuyến chưa được giao; token hết hạn/phiên bị thu hồi bị xử lý đúng; route trái quyền trả 403 hoặc 404 phù hợp.

Áp dụng JWT ngắn hạn, rotation, logout all, xác thực email và reset mật khẩu bằng token dùng một lần có hạn, chỉ lưu hash. Rate limit theo IP/tài khoản; cookie HttpOnly, Secure và CSRF phù hợp.

# 6. Admin – quản trị hệ thống

Mục tiêu: cấu hình đủ dữ liệu để User đặt vé và Driver/Employee vận hành. Tech: Identity role management, EF Core CRUD, FluentValidation hoặc validation tích hợp, dashboard và audit log.

| ID / chức năng       | API đích đề xuất / service                                         | Xong khi                                               |
|----------------------|--------------------------------------------------------------------|--------------------------------------------------------|
| AD1 Tài khoản nội bộ | POST /admin/staff; PATCH /admin/staff/{id}/status (Auth/Driver/Employee) | Tạo Driver/Employee đúng nhà xe; khóa và thu hồi phiên |
| AD2 Danh mục         | /admin/operators, /stations, /routes (Catalog); /admin/vehicles (Fleet)             | CRUD hợp lệ; không xóa cứng dữ liệu đang tham chiếu    |
| AD3 Lịch chạy        | POST /admin/trips; PATCH /admin/trips/{id} (Trip)                  | Sinh snapshot ghế, không trùng lịch xe                 |
| AD4 Phân công        | PUT /admin/trips/{id}/assignment (Dispatch)                                | Tài xế hoạt động, cùng nhà xe, không trùng lịch        |
| AD5 Giám sát vé      | GET /admin/bookings; /admin/payments (Booking/Payment)             | Lọc, phân trang, không lộ dữ liệu thẻ                  |
| AD6 Báo cáo          | GET /admin/reports/revenue (Reporting)                             | Tổng giao dịch thành công trừ hoàn tiền; đối soát đúng |
| AD7 Xử lý sự cố      | POST /admin/trips/{id}/cancel (Trip/Booking)                       | Audit, ngừng bán; khởi tạo hủy/hoàn tiền và thông báo  |

## Giao diện

Dashboard, quản lý tài khoản, nhà xe, tuyến/bến, xe/sơ đồ ghế, lịch chạy, phân công tài xế, danh sách vé, giao dịch và báo cáo. Không cho sửa trực tiếp trạng thái thanh toán thành thành công.

## Test bắt buộc

Tạo hai chuyến có thời gian vận hành chồng nhau cho cùng xe/tài xế bị từ chối (có giờ kết thúc hoặc thời lượng dự kiến). Hủy chuyến đang có vé tạo quy trình bù trừ đáng tin; thử lại không hoàn tiền hai lần. Mọi thao tác quản trị có audit.

# 7. User – hành khách

Tech: form validation, JWT/refresh cookie, REST API, PostgreSQL transaction, idempotency key, checkout sandbox và polling trạng thái thanh toán.

| ID / chức năng    | API đích đề xuất / service                          | Xong khi                                            |
|-------------------|-----------------------------------------------------|-----------------------------------------------------|
| US1 Tài khoản     | /auth/register, /login, /refresh; /users/me         | Đăng ký, xác thực email, hồ sơ, quên mật khẩu       |
| US2 Tìm chuyến    | GET /trips/search; /trips/{id}/seats (Trip)         | Lọc đi/đến/ngày; ghế có trạng thái chính xác        |
| US3 Giữ ghế       | POST /bookings (Booking → Trip)                     | Giữ toàn bộ ghế hoặc không giữ; TTL đề xuất 10 phút |
| US4 Thanh toán    | POST /bookings/{id}/checkout (Payment)              | Hosted sandbox; giá server tính; webhook xác minh   |
| US5 Vé và lịch sử | GET /bookings/me; /tickets/me             | Chỉ chủ vé đọc; có mã vé/QR sau xác nhận            |
| US6 Hủy vé        | POST /bookings/{id}/cancel                          | Kiểm tra chính sách; theo dõi hoàn tiền             |
| US7 Thông báo     | Email xác nhận, hủy, thay đổi chuyến (Notification) | Lỗi email không mất vé; retry job                   |

## Luồng và trạng thái

AVAILABLE → HELD → SOLD; nếu hold hết hạn thì AVAILABLE. Booking: PENDING_HOLD → AWAITING_PAYMENT → CONFIRMED hoặc EXPIRED/CANCELLED. Chỉ xác nhận sau webhook hợp lệ và Trip chốt ghế. Thanh toán đến muộn mà không chốt được ghế thì REFUND_PENDING tại Payment, không cấp vé.

## Test bắt buộc

100 request tranh một ghế: đúng một hold thành công. Webhook lặp không tạo vé trùng; redirect thành công không tự xác nhận vé. User A không đọc vé B. Hết hạn giữ ghế phải mở lại ghế; hủy sau check-in bị từ chối theo chính sách MVP.

# 8. Driver – tài xế

Tech: giao diện responsive trên điện thoại, authorization theo assignment, state machine, optimistic concurrency (version), audit log. Không thu GPS thật; tài xế xác nhận trạng thái chuyến để kích hoạt mô phỏng, thao tác khi xe đã dừng an toàn.

| ID / chức năng      | API đích đề xuất / service                       | Xong khi                                                                       |
|---------------------|--------------------------------------------------|--------------------------------------------------------------------------------|
| DR1 Lịch cá nhân    | GET /drivers/me/assignments (Dispatch)                         | Chỉ thấy chuyến được phân công; lọc ngày/trạng thái                            |
| DR2 Chi tiết chuyến | GET /driver/trips/{id} (Trip)                    | Hiện xe, tuyến, bến, giờ chạy và thông tin cần thiết                           |
| DR3 Danh sách khách | GET /trips/{id}/manifest (Ticket)        | Chỉ tên, ghế, điểm đón/trả, trạng thái check-in; không lộ thông tin thanh toán |
| DR4 Nhận chuyến     | POST /driver/trips/{id}/ack (Trip)               | Ghi thời điểm xác nhận; gửi lại không trùng                                    |
| DR5 Trạng thái      | POST /driver/trips/{id}/depart; /complete (Trip) | Chỉ chuyển trạng thái hợp lệ, lưu actor/time                                   |
| DR6 Báo sự cố       | POST /driver/trips/{id}/incidents (Trip)         | Ghi báo cáo chậm/hỏng xe; Admin nhận thông báo                                 |

## Luồng nghiệp vụ

SCHEDULED → BOARDING (Employee mở check-in) → DEPARTED → COMPLETED. Admin có thể hủy trước khi khởi hành; Driver không tự hủy chuyến hay đổi xe. Không cho kết thúc trước khi khởi hành. Khi khởi hành, Trip ngừng bán ghế; Ticket khóa check-in. Không ghi chồng trạng thái do request đến muộn.

## Test bắt buộc

Driver A không đọc manifest chuyến B; tài xế bị thay thế mất quyền trên chuyến cũ; gửi depart hai lần chỉ có một hiệu ứng; complete sai thứ tự bị từ chối. Nếu mất mạng, giao diện báo chưa đồng bộ và không giả báo thành công; V2 mới cân nhắc offline read-only.

# 9. Employee – bán vé và điều phối

Tech: policy theo operatorId, giao diện POS đơn giản, QR scanner qua camera hoặc nhập mã tay, transaction check-in, idempotency, audit. Bán vé tại quầy dùng đúng quy trình hold và thanh toán sandbox như User, không có đường tắt cấp vé.

| ID / chức năng      | API đích đề xuất / service                            | Xong khi                                                 |
|---------------------|-------------------------------------------------------|----------------------------------------------------------|
| EM1 Lịch nhà xe     | GET /employee/trips (Trip)                            | Chỉ thấy chuyến của nhà xe mình                          |
| EM2 Bán vé hộ       | POST /employee/bookings (Booking)                     | Ghi createdBy, thông tin khách tối thiểu; dùng cùng hold |
| EM3 Thanh toán quầy | POST /employee/bookings/{id}/checkout (Payment)       | Sandbox; không tự đánh dấu đã trả tiền                   |
| EM4 Mở check-in     | POST /employee/trips/{id}/boarding (Trip)             | Chỉ chuyến đúng nhà xe và thời gian cho phép             |
| EM5 Check-in QR     | POST /tickets/check-in (Ticket)         | Vé hợp lệ, đúng chuyến, chưa hủy, chưa check-in          |
| EM6 Hỗ trợ khách    | GET /employee/bookings; POST /.../{id}/cancel-request | Tìm vé trong phạm vi; hủy/hoàn tiền qua chính sách       |
| EM7 Báo cáo ca      | GET /employee/reports/shift (Reporting)               | Số vé bán/check-in và giao dịch sandbox của ca           |

## Quy tắc check-in

QR chỉ chứa mã vé khó đoán, không chứa dữ liệu cá nhân. Ticket kiểm tra trạng thái Issued và booking đã xác nhận, tripId, quyền nhân viên, cửa sổ boarding và cập nhật check-in nguyên tử. Check-in và hủy vé cạnh tranh phải có kết quả nhất quán. Với mất kết nối, không cho check-in offline trong MVP.

## Test bắt buộc

Quét cùng vé đồng thời hai thiết bị: một lần thành công. Vé sai chuyến, đã hủy, chưa thanh toán hoặc của nhà xe khác bị từ chối. User và Employee tranh cùng ghế không bán trùng. Employee không được tự cấp quyền, đổi giá hoặc duyệt hoàn tiền ngoài chính sách.

# 10. Hợp đồng API và backlog cho 15 service

Route dưới đây là hợp đồng đích sau Gateway; kiểm tra route hiện tại trước khi sửa. Mỗi dòng là một nhóm task, cần OpenAPI request/response, validation, policy, migration và test. Endpoint nội bộ không public.

## 10.1. Hợp đồng đích theo từng service

| ID / service | API công khai hoặc nội bộ | Nghiệm thu |
|---|---|---|
| S01 Auth | POST /auth/register, /login, /refresh, /logout, /logout-all, /verify-email, /forgot-password, /reset-password; POST /admin/accounts; PATCH /admin/accounts/{id}/status | Chỉ User tự đăng ký; tài khoản nội bộ do Admin cấp; refresh reuse thu hồi family |
| S02 User | GET/PATCH /users/me; GET /admin/users | Chủ hồ sơ mới được sửa; Admin chỉ đọc thông tin cần thiết |
| S03 Catalog | GET /operators, /routes, /stations; CRUD /admin/operators, /admin/routes, /admin/stations | Tuyến có điểm đi/đến hợp lệ, không xóa dữ liệu đang tham chiếu |
| S04 Fleet | CRUD /admin/vehicles, /admin/seat-layouts; POST /admin/vehicles/{id}/maintenance; GET /vehicles/{id} | Xe bảo trì không được phân công; sơ đồ ghế có mã duy nhất |
| S05 Driver | GET/PATCH /drivers/me; GET /drivers/me/schedule; CRUD /admin/drivers; POST /admin/drivers/{id}/licenses | Giấy phép hết hạn không được phân công; tài xế chỉ sửa trường cho phép |
| S06 Employee | GET /employees/me, /employees/me/shifts; POST /shifts/{id}/clock-in, /clock-out; CRUD /admin/employees, /admin/shifts | Chấm công một lần mỗi mốc; scope nhà xe, ca hợp lệ |
| S07 Dispatch | PUT /admin/trips/{id}/assignment; GET /drivers/me/assignments; POST /assignments/{id}/accept, /decline; GET /employee/dispatch | Xe/tài xế không chồng lịch; thay đổi phân công được audit |
| S08 Trip | GET /trips/search, /trips/{id}, /trips/{id}/seats; POST /admin/trips; POST /trips/{id}/depart, /complete, /incidents; RPC nội bộ HoldSeats, CommitHold, ReleaseHold (mục 19; hoặc lệnh Saga) | Hold nguyên tử, chuyển trạng thái đúng, chỉ tài xế được giao cập nhật |
| S09 Booking | POST /bookings; GET /bookings/me, /bookings/{id}; POST /bookings/{id}/cancel; POST /employee/bookings | Idempotency key, giá server, bán tại quầy dùng cùng tồn kho |
| S10 Payment | POST /bookings/{id}/checkout; POST /payments/webhooks/{provider}; GET /payments/{id}; RPC nội bộ RequestRefund hoặc lệnh Saga | Xác minh webhook, số tiền, currency; không lưu thông tin thẻ |
| S11 Ticket | GET /tickets/me, /tickets/{id}; GET /trips/{id}/manifest; POST /trips/{id}/boarding/open, /close; POST /tickets/check-in | Một vé mỗi booking item; QR khó đoán, check-in nguyên tử, vé hủy không hợp lệ |
| S12 Tracking | POST /api/tracking/trips/{id}/start, /pause, /resume, /stop; GET /api/tracking/trips/{id}/latest, /history, /progress; hub /hubs/tracking | Admin start/stop, Driver được phân công pause/resume; User có vé hợp lệ đọc; kết thúc chuyến thì dừng |
| S13 Notification | GET /notifications/me; PATCH /notifications/{id}/read; worker nội bộ | Retry có giới hạn, dedup theo event/template/recipient |
| S14 Reporting | GET /admin/reports/revenue, /trips; GET /employee/reports/shifts/{id}; GET /drivers/me/statistics | Đối soát Payment, giới hạn dữ liệu theo role và operator |
| S15 Audit | GET /admin/audit/events; consumer nội bộ | Append-only, lọc theo thời gian/actor/target, không chứa token hoặc dữ liệu thẻ |

## 10.2. Luồng tích hợp và trạng thái

```mermaid
flowchart TD
  FE[Angular: Admin / User / Driver / Employee] --> GW[YARP Gateway]
  GW --> A[Auth / User]
  GW --> C[Catalog / Fleet]
  GW --> W[Driver / Employee / Dispatch]
  GW --> T[Trip]
  GW --> B[Booking / Payment / Ticket]
  GW --> X[Tracking / Notification / Reporting / Audit]
  B <-->|gRPC queries| T
  W <-->|gRPC queries| T
  T --> MQ[RabbitMQ: events]
  B --> MQ
  W --> MQ
  MQ --> X
```

- Trip: Draft → Scheduled → Boarding → Departed → Completed; Cancelled chỉ từ trạng thái được chính sách cho phép. Khi đóng boarding phải có barrier bền vững ngăn check-in mới trước khi depart.
- Dispatch: Pending → Assigned → Accepted → Completed; Declined/Reassigned/Cancelled có lịch sử. Dùng reservation riêng cho cả xe và tài xế; khóa theo thứ tự nhất quán, chống overlap ở database.
- Seat: Available → Held → Sold; Held → Available khi hết hạn hoặc hủy. Commit yêu cầu đúng holdId, bookingId và chưa hết hạn; không tái bán ghế Sold ngoài quy trình hủy hợp lệ.
- Booking: PendingHold → AwaitingPayment → Confirmed; Expired/Cancelled/RefundPending/Refunded theo Saga. Payment đến muộn sau khi mất hold phải hoàn tiền hoặc xử lý ngoại lệ có audit; không giành lại ghế đã bán.
- Payment: Pending → Succeeded/Failed/Expired; Succeeded → RefundPending → Refunded/PartiallyRefunded. Provider là nguồn xác nhận giao dịch sandbox.
- Ticket: Issued → CheckedIn hoặc Voided. Phát hành bằng unique booking_item_id; QR chứa token ngẫu nhiên hoặc chữ ký, không chứa PII. Check-in kiểm tra chuyến, boarding session và quyền nhân viên; unique ticket_id trong checkin_records.
- Tracking: Pending → Active ↔ Paused → Ended; lưu vị trí mô phỏng theo sequence, bỏ bản cũ, đánh dấu stale; không tích hợp GPS thật.

| Event | Producer | Consumer / hiệu ứng |
|---|---|---|
| AccountProvisioned / AccountDisabled | Auth | User, Driver, Employee; tạo hồ sơ hoặc khóa quyền |
| VehicleUnavailable / DriverUnavailable | Fleet / Driver | Dispatch; đánh dấu phân công cần xử lý, không tự đổi chuyến đang chạy |
| AssignmentAccepted | Dispatch | Trip; cập nhật snapshot phân công |
| SeatHoldExpired | Trip | Booking; hết hạn Saga |
| PaymentSucceeded / PaymentRefunded | Payment | Booking, Reporting; cập nhật đơn hoặc hoàn tiền |
| BookingConfirmed / BookingCancelled | Booking | Ticket, Notification, Reporting; phát hành/hủy vé |
| TicketIssued / TicketCheckedIn | Ticket | Notification, Reporting; cập nhật read model |
| TripDeparted / TripCompleted / TripCancelled | Trip | Dispatch, Tracking, Booking, Notification, Reporting |
| ShiftClosed | Employee | Reporting; tổng hợp ca |
| AuditRecorded | Mọi service nghiệp vụ | Audit; ghi bản ghi duy nhất theo eventId |

## 10.3. Công nghệ bổ sung và quy tắc vận hành

| Thành phần | Lựa chọn | Phase |
|---|---|---|
| Frontend | Angular, TypeScript, Angular Material, Reactive Forms, route guards | V1–V3 |
| Backend | ASP.NET Core, EF Core/Npgsql; Dapper chỉ cho truy vấn báo cáo cần tối ưu | V1–V3 |
| Gateway | YARP, ASP.NET rate limiter | V1 |
| Message broker | RabbitMQ + MassTransit, durable queues, retry/DLQ, outbox/inbox | V1 |
| Job | BackgroundService hoặc Quartz.NET khi cần lịch định kỳ | V1 |
| QR | QRCoder, ZXing (hoặc thư viện tương thích sau audit) | V1 |
| Tracking mô phỏng | .NET BackgroundService, PostgreSQL/EF Core, Redis tùy chọn, SignalR, Leaflet/OpenStreetMap theo điều khoản sử dụng | V3 |
| Cache | Redis cho read model và vị trí tạm, không thay DB | V3/điểm cộng |
| File | MinIO cho tài liệu nghiệp vụ nếu cần; private bucket, signed URL, giới hạn upload | V2/điểm cộng |
| Reliability | HttpClientFactory, Polly hoặc resilience handler, timeout và retry idempotent | V1 |
| Observability | Serilog, OpenTelemetry, Prometheus, Grafana | V1 cơ bản; V3 đầy đủ |
| Testing | xUnit, Moq, Testcontainers, Playwright, k6 | V1–V3 |

## 10.4. Di chuyển dữ liệu từ 7 service hiện tại

- Audit schema thật trước. Không tạo Workforce nếu đã chọn Driver và Employee riêng.
- V1 tách dữ liệu vé/check-in khỏi Booking sang Ticket: backfill có checkpoint, đối soát booking item và ticket, chuyển route sau khi đọc đúng; Booking giữ trạng thái đơn, không ghi vé mới sau cutover.
- V2 chuyển xe và seat layout từ Catalog sang Fleet; giữ mapping ID, Trip lưu snapshot bất biến. Chuyển phân công từ Trip sang Dispatch; kiểm tra overlap và trạng thái chuyến trước cutover.
- Dùng migration expand/contract, rehearsal trên bản backup đã ẩn dữ liệu nhạy cảm, có rollback plan. Không dual-write tùy tiện; dùng outbox hoặc tạm dừng ghi có kiểm soát khi chuyển ownership.
- V3 replay event vào Reporting/Audit; dữ liệu báo cáo không được ghi ngược vào Payment. Tracking có retention đề xuất 7 ngày cho dữ liệu demo, dọn bằng job định kỳ; không lưu vị trí thiết bị thật.

## 10.5. Phân quyền bổ sung theo service

| Phạm vi | Admin | User | Driver | Employee |
|---|---|---|---|---|
| Fleet | Quản trị | Snapshot công khai cần thiết | Xe được giao | Xe nhà xe |
| Driver | Quản trị | Không | Hồ sơ và lịch của mình | Đọc tối thiểu nhà xe |
| Employee | Quản trị | Không | Không | Hồ sơ và ca của mình |
| Dispatch | Quản trị | Không | Nhận/từ chối chuyến của mình | Xem/điều phối nếu có policy |
| Ticket | Giám sát có audit | Vé của mình | Manifest tối thiểu chuyến được giao | Check-in chuyến nhà xe/ca hợp lệ |
| Tracking | Giám sát và điều khiển mô phỏng có audit | Chuyến có vé hợp lệ | Xem chuyến được giao, xác nhận trạng thái qua Trip | Theo dõi chuyến nhà xe |
| Reporting | Toàn hệ thống | Không | Thống kê cá nhân | Báo cáo ca/nhà xe theo policy |
| Audit | Đọc có kiểm soát | Không | Không | Không |

## 10.6. Tiêu chí nghiệm thu service mới

- [ ] Fleet: hai lịch bảo trì hoặc lịch xe xung đột không cho tạo phân công không hợp lệ; thay sơ đồ không đổi vé đã bán.
- [ ] Driver: giấy phép hết hạn, tài khoản bị khóa hoặc khác nhà xe bị từ chối phân công.
- [ ] Employee: chấm công trùng không tạo bản ghi thứ hai; nhân viên A không truy cập ca nhà xe B.
- [ ] Dispatch: 20 request đồng thời phân công cùng xe/tài xế vào các chuyến chồng lịch, chỉ kết quả không xung đột được commit.
- [ ] Ticket: replay BookingConfirmed 5 lần chỉ phát một vé/item; 20 request check-in một QR chỉ có một hiệu ứng; QR đã void bị từ chối.
- [ ] Tracking: bản tin cũ không ghi đè vị trí mới; chuyến hoàn thành dừng mô phỏng; không lộ tọa độ cho người không có quyền; không yêu cầu quyền định vị.
- [ ] Reporting: replay event không nhân đôi doanh thu; tổng tiền đã thanh toán trừ refund khớp dữ liệu Payment theo kỳ và currency.
- [ ] Audit: mỗi event chỉ ghi một lần, log có correlationId, không sửa/xóa qua API thông thường; truy vấn trái quyền bị từ chối.
- [ ] Gateway: route đúng, CORS allowlist, rate limit, không expose /internal hoặc database; service vẫn kiểm tra authorization riêng.

## 10.7. Tracking Service – GPS Simulation

### Phạm vi và công nghệ

- Không dùng GPS thật, Browser Geolocation, thiết bị định vị hay PostGIS. Dữ liệu tuyến được seed từ danh sách tọa độ giả lập/định sẵn; không cần API dẫn đường trả phí.
- ASP.NET Core Web API, .NET BackgroundService, EF Core/Npgsql, PostgreSQL, RabbitMQ/MassTransit, SignalR; Redis chỉ cache vị trí mới nhất nếu cần. Frontend Angular, Leaflet và OpenStreetMap (tuân thủ điều khoản tile và ghi công); có thể dùng sơ đồ tuyến đơn giản khi bản đồ không khả dụng.
- UI luôn ghi rõ **Simulation / Vị trí mô phỏng**; ETA chỉ là ước lượng theo kịch bản, không phải giờ đến thực tế.

### Luồng xử lý

1. Driver được phân công xác nhận khởi hành qua Trip Service. Trip commit trạng thái và outbox `TripDeparted`.
2. Tracking nhận event qua RabbitMQ/MassTransit, inbox chống trùng; tạo tối đa một phiên mô phỏng cho mỗi trip, lấy snapshot waypoint từ Catalog qua API/seed.
3. BackgroundService cập nhật vị trí theo thứ tự waypoint, mặc định mỗi 5 giây; tốc độ demo cấu hình được. Có thể nội suy tuyến tính giữa hai điểm. Không cập nhật nếu phiên Paused hoặc Ended.
4. PostgreSQL lưu sequence, vị trí và tiến độ trong transaction; Redis (nếu bật) chỉ lưu cache. Sau commit, SignalR phát `LocationUpdated` đến nhóm chuyến đã xác thực. Client reconnect gọi API latest để đồng bộ lại.
5. `TripCompleted` hoặc `TripCancelled` dừng mô phỏng. Nếu mô phỏng chạy hết waypoint trước khi tài xế xác nhận kết thúc, hiển thị tiến độ 100%, không tự thay đổi trạng thái nghiệp vụ Trip.
6. Worker restart đọc checkpoint từ database. Dùng khóa dòng hoặc lease để tránh hai replica cùng tiến phiên. Dedupe event và kiểm tra trạng thái Trip khi nhận sự kiện muộn; không mở lại phiên đã kết thúc.

### Khởi hành tự động hoặc thủ công (V4)

Mặc định Manual Start: Driver bấm Start Trip một lần; Trip Service kiểm tra phân công, boarding và chuyển Departed. Event chuẩn là `TripDeparted` (không tạo event TripStarted trùng nghĩa). Tracking tự chạy ở backend, không phụ thuộc tab trình duyệt. Theo yêu cầu Phase 11, chỉ Driver được phân công có thể pause/resume mô phỏng để nghỉ và tiếp tục; Admin start/stop phiên demo. Employee không ghi tọa độ.

Scheduled Start là chế độ demo tùy chọn: Quartz.NET chạy tại Trip Service, gọi cùng use case DepartTrip khi đến giờ UTC và đủ điều kiện; không bỏ qua boarding barrier, phân công hay chính sách khởi hành. Nếu không đủ điều kiện, ghi lý do và chờ xử lý. Job dùng khóa/idempotency theo tripId. Không chạy lịch song song tạo hai lần khởi hành.

```json
{
  "TrackingSimulation": {
    "Enabled": true,
    "AutoStart": false,
    "UpdateIntervalSeconds": 5,
    "SpeedMultiplier": 60,
    "AutoStopAtDestination": true,
    "ResumeOnRestart": true
  }
}
```

AutoStart chỉ điều khiển lịch khởi hành ở Trip; các tham số tốc độ ở Tracking. Tốc độ 60 là tỷ lệ thời gian mô phỏng, không phải vận tốc km/h. Tới cuối tuyến thì dừng phiên, không tự hoàn thành Trip. Lưu checkpoint và next_tick_at; khi restart tiếp tục từ checkpoint, không phát hàng loạt tick quá hạn. Test đóng browser, scheduler chạy trùng, chuyến thiếu điều kiện, tự dừng cuối tuyến và restart.

### Dữ liệu đề xuất (database riêng)

| Bảng | Cột chính / ràng buộc |
|---|---|
| route_waypoints | id, route_id, route_version, sequence, latitude, longitude; unique(route_id, route_version, sequence); snapshot theo phiên |
| tracking_sessions | id, trip_id (unique), route_version, status, current_sequence, progress_percent, updated_at, version, next_tick_at |
| vehicle_locations | id, session_id, sequence, latitude, longitude, simulated_at; unique(session_id, sequence); index(session_id, sequence) |
| simulation_configs | id, interval_seconds (mặc định 5), speed_multiplier, updated_at; giới hạn hợp lệ phía server |

### API contract và quyền

Base path qua Gateway: `/api/tracking/trips/{tripId}`. Admin được start/stop, Driver được phân công mới được pause/resume; mọi thao tác có audit. Không role nào gửi tọa độ tùy ý. Start chỉ khi Trip đang chạy; stop là kết thúc phiên mô phỏng, không kết thúc Trip. Khi Trip đã kết thúc không start/resume lại. Reset demo bằng chuyến mẫu mới.

| Method | Suffix | Kết quả / quyền |
|---|---|---|
| POST | /start | 200/201 phiên mô phỏng; idempotent |
| POST | /pause | 200; tạm dừng Active |
| POST | /resume | 200; tiếp tục Paused |
| POST | /stop | 200; chuyển Ended, idempotent |
| GET | /latest | Vị trí mới nhất, sequence, simulatedAt, stale, isSimulated=true |
| GET | /history | Lịch sử phân trang cursor; Admin hoặc nhân sự có policy theo chuyến |
| GET | /progress | progressPercent, status, estimatedArrival (có thể null), isSimulated=true |

GET latest/progress: Admin, User có vé hợp lệ của chuyến, Driver được giao, Employee thuộc nhà xe có quyền. Hub `/hubs/tracking` kiểm tra quyền khi join nhóm trip và thu hồi khi quyền thay đổi. 401/403 khi không đủ quyền, 404 khi không có tài nguyên theo chính sách chống lộ ID, 409 khi chuyển trạng thái sai. Không nhận latitude/longitude tùy ý từ client.

### Nghiệm thu và test demo

- [ ] Seed một tuyến và một chuyến mẫu; start làm marker di chuyển theo waypoint; UI ghi rõ mô phỏng.
- [ ] Pause không tăng sequence; resume tiếp tục đúng checkpoint; không cần vị trí điện thoại.
- [ ] Replay TripDeparted 5 lần chỉ tạo một session; hai worker không tăng tiến độ trùng.
- [ ] Restart worker giữa chuyến, tiếp tục từ checkpoint; mất Redis vẫn đọc được PostgreSQL.
- [ ] TripCompleted/TripCancelled dừng cập nhật; event cũ không mở lại phiên.
- [ ] User không có vé, Driver khác chuyến, Employee khác nhà xe bị từ chối API/hub.
- [ ] SignalR reconnect đồng bộ latest; bản tin sai thứ tự không làm marker đi lùi; khi mất kết nối hiển thị stale.
- [ ] Test bằng xUnit, Testcontainers và Playwright; lịch sử demo tự dọn sau 7 ngày theo cấu hình.

# 11. Luồng đặt vé và yêu cầu hệ thống

1\. Booking tạo bản ghi PENDING_HOLD theo idempotency key; Trip giữ ghế nguyên tử trong transaction, trả hold_id và hạn (đề xuất 10 phút). 2. Booking chuyển AWAITING_PAYMENT, Payment tạo phiên checkout với số tiền server tính. 3. Webhook hợp lệ được ghi bền vững; Booking yêu cầu Trip chốt ghế nếu hold còn hiệu lực. 4. Chỉ khi Trip xác nhận SOLD thì Booking chuyển CONFIRMED và phát BookingConfirmed để Ticket phát hành vé rồi Notification gửi thông báo.

Nếu hết hạn trước khi chốt: Trip nhả ghế, Booking EXPIRED. Thanh toán đến muộn mà ghế không còn hợp lệ thì chuyển REFUND_PENDING và hoàn tiền sandbox, không cấp vé. Nếu timeout không rõ kết quả, truy vấn theo hold_id hoặc retry idempotent trước khi bù trừ.

Trạng thái đề xuất: ghế AVAILABLE → HELD → SOLD, hoặc HELD → AVAILABLE khi nhả ghế. Booking PENDING_HOLD → AWAITING_PAYMENT → CONFIRMED / EXPIRED / CANCELLED; CONFIRMED → CANCELLED theo chính sách. Payment PENDING → SUCCEEDED hoặc FAILED; SUCCEEDED → REFUND_PENDING → REFUNDED.

## API dùng chung

| Nhóm    | API đích                                                                    | Quyền                    |
|---------|-----------------------------------------------------------------------------|--------------------------|
| Auth    | POST /auth/register, /auth/login, /auth/refresh, /auth/logout; GET /auth/me | Công khai / chủ phiên    |
| User    | GET/PATCH /users/me                                                         | Chủ hồ sơ                |
| Search  | GET /api/locations; GET /api/trips/search                                   | Công khai hoặc đăng nhập |
| Trip    | GET /trips/{id}/seats; RPC HoldSeats/CommitHold/ReleaseHold hoặc lệnh Saga           | Đọc / nội bộ             |
| Booking | POST /api/bookings; GET /api/bookings/{id}; POST /api/bookings/{id}/cancel  | Chủ booking              |
| Payment | POST /api/bookings/{id}/checkout; POST /webhooks/payment                    | Chủ booking / provider   |
| Admin   | CRUD danh mục, chuyến; xem sự cố                                            | ADMIN                    |

## Hạ tầng và giám sát

## A9 Hạ tầng và API chung

Yêu cầu: Compose một lệnh, seed idempotent, migration có phiên bản; lỗi Problem Details nhất quán, health live/ready; CI build/test/scan. Backup ngoài máy, thử restore.

Nghiệm thu: Máy sạch chạy được demo; pipeline xanh; restore dữ liệu có biên bản; DB và nội bộ không mở ra internet.

## A10 Giám sát

Yêu cầu: Log JSON có correlation ID, metrics latency/error, backlog outbox, hold hết hạn, webhook lỗi, DB pool, notification retry; dashboard và cảnh báo.

Nghiệm thu: Có dashboard từ lần chạy thật; giả lập backlog hoặc lỗi và thấy cảnh báo.

# 12. Phần B – Nâng cao bắt buộc

## B1 Chống double booking

Yêu cầu: Khóa dòng hoặc UPDATE có điều kiện tại Trip; khóa nhiều ghế theo thứ tự ổn định; transaction ngắn.

Nghiệm thu: 100 request đồng thời tranh một ghế: đúng 1 hold thành công; không có ghế bán trùng.

## B2 Saga và phục hồi lỗi từng phần

Yêu cầu: Persist từng bước, timeout hữu hạn, retry có backoff/jitter, compensation idempotent; xử lý race giữa expire và confirm bằng trạng thái có điều kiện tại Trip.

Nghiệm thu: Dừng Booking sau khi Trip giữ ghế; phục hồi không mất hold hoặc tạo trùng; ghế được chốt hoặc nhả đúng.

## B3 Outbox/inbox đáng tin

Yêu cầu: Event cùng transaction với dữ liệu; ID duy nhất, version, lease, retry, dead-letter và replay có kiểm soát. Consumer ghi inbox cùng thay đổi nghiệp vụ.

Nghiệm thu: Crash sau commit, gửi cùng event 5 lần, event sai thứ tự: hiệu ứng nghiệp vụ đúng một lần.

## B4 Refresh token rotation

Yêu cầu: Đổi token mỗi lần refresh; phát hiện reuse, thu hồi token family; logout all; giới hạn đăng nhập theo IP và tài khoản.

Nghiệm thu: Replay refresh token cũ bị từ chối và family bị thu hồi; audit không chứa token.

## B5 Webhook và đối soát

Yêu cầu: Deduplicate provider event; không chuyển trạng thái lùi; đối soát định kỳ theo provider, xử lý webhook thiếu và hoàn tiền muộn.

Nghiệm thu: Webhook trùng, ngược thứ tự, bị mất đều hội tụ đúng trạng thái cuối.

## B6 Hiệu năng và phân trang

Yêu cầu: Index theo truy vấn thực tế, cursor ổn định; k6 đo tìm chuyến và giữ ghế. Cache chỉ sau khi có baseline.

Nghiệm thu: Mục tiêu demo 20 concurrent users trong 15 phút, tải hỗn hợp 10–20 request/s là mục tiêu tham khảo, p95 API dưới 500 ms, lỗi hệ thống dưới 1%; đo riêng search/hold và báo cáo số liệu thật. Xem mục 20.

B7 – Check-in và vận hành đồng thời: kiểm thử tranh chấp QR, depart/check-in, cancel/hold và phân công chồng lịch; chỉ có hiệu ứng hợp lệ. B8 – Projection báo cáo: replay, chống trùng sự kiện và đối soát với Payment.

# 13. Phần C – Điểm cộng

## C1 Redis cache

Yêu cầu: Cache-aside danh mục/tìm chuyến, TTL jitter và chống stampede. Không dùng cache làm quyết định cuối về ghế.

Nghiệm thu: Tắt Redis không gây mất vé; so sánh p95 và cache hit trước/sau.

## C2 Tracing phân tán

Yêu cầu: OpenTelemetry, trace ID qua HTTP, gRPC và outbox; dashboard liên kết log.

Nghiệm thu: Một trace thể hiện luồng đặt vé qua nhiều service.

## C3 Bảo mật nội bộ nâng cao

Yêu cầu: Thay shared API key bằng danh tính riêng từng service, quyền tối thiểu; bổ sung quét bảo mật trong CI.

Nghiệm thu: Service không có quyền không gọi được endpoint nội bộ.

## C4 Triển khai ít downtime

Điểm cộng ngoài cấu hình demo mặc định: nếu cần thử nghiệm, reverse proxy và hai replica cho API phù hợp; migration expand/contract, rollback. Không yêu cầu chạy hai replica khi phát hành demo.

Nghiệm thu: Load test liên tục khi deploy; công bố lỗi thực đo, ghi rõ một host vẫn là SPOF.

Tracking, Reporting và Audit là phạm vi V3; không chặn release V1/V2. Tracking chỉ sử dụng dữ liệu mô phỏng; GPS thật và PostGIS không thuộc phạm vi dự án. Ticket là bắt buộc từ V1, không còn thuộc Booking.

## Không mở rộng trước khi MVP ổn định

QR check-in thuộc V1/V2; báo cáo đầy đủ thuộc V3. Không thêm Kafka, Kubernetes hay Elasticsearch nếu không có nhu cầu đo được.

# 14. Xử lý sự cố

| Sự cố                  | Hành vi bắt buộc / test                                                                           |
|------------------------|---------------------------------------------------------------------------------------------------|
| User không sẵn sàng    | Đăng ký trả pending; outbox thử lại, không cấp JWT khi hồ sơ chưa sẵn sàng.                       |
| Catalog lỗi            | Không tạo chuyến mới với tham chiếu chưa xác minh; dữ liệu snapshot cũ vẫn dùng được nếu an toàn. |
| Trip lỗi               | Không xác nhận giữ ghế khi chưa biết kết quả; retry theo ID; thông báo tạm thời.                  |
| Booking crash          | Saga khôi phục từ trạng thái bền vững; hold hết hạn được nhả.                                     |
| Payment/provider lỗi   | Booking chờ hoặc hết hạn; không phát vé giả; đối soát khi phục hồi.                               |
| Webhook đến muộn       | Không bán lại ghế đã cấp cho người khác; hoàn tiền nếu không thể chốt.                            |
| Notification lỗi       | Không rollback vé; retry job, trạng thái lỗi có thể quan sát.                                     |
| Event trùng/mất thứ tự | Inbox và version ngăn hiệu ứng trùng hoặc ghi đè dữ liệu mới.                                     |
| Postgres mất kết nối   | Fail closed với thao tác ghi; trả lỗi có kiểm soát; không xác nhận thành công giả.                |
| Máy chủ chết           | Khôi phục từ backup; một host không có HA cấp máy.                                                |

Driver, Employee hoặc Dispatch lỗi: từ chối thao tác nội bộ nếu không xác minh quyền; Reporting lỗi: không chặn đặt vé, khôi phục projection từ event. Không check-in offline trong MVP. Fleet lỗi: chặn phân công mới khi không xác minh được xe. Ticket lỗi: đơn đã xác nhận giữ nguyên, retry phát hành; không check-in giả. Tracking lỗi: hiển thị vị trí cuối kèm thời gian/stale. Audit lỗi: outbox nguồn giữ sự kiện để gửi lại; không bỏ mất audit của thao tác nhạy cảm.

Phase 10 implementation: Employee chấm công theo ca và nhà xe hiện hành, bán vé tại quầy bằng Booking hold/giá từ Trip và sandbox Payment hiện có. Ticket kiểm tra QR trong giao dịch có khóa hàng vé và trạng thái boarding, ghi check-in một lần cùng outbox. Yêu cầu hủy của Employee chỉ được lưu `PENDING_REVIEW`, không tự động hoàn tiền. Báo cáo ca là số liệu vận hành tổng hợp từ Booking/Ticket; Reporting projection đầy đủ thuộc Phase 12. [CI run 47508603083](https://github.com/ngok0495-beep/CV/actions/runs/47508603083) đã pass toàn bộ Phase 0–10 trên source commit `316ad73`. Xem [D30](decisions/D30-employee-counter-and-checkin.md) và [audit Phase 10](audits/phase-10.md).

Backup mỗi ngày, lưu ngoài máy chủ, giữ 7 ngày; mục tiêu RPO 24 giờ, RTO 2 giờ, phải đo khi diễn tập restore.

## Bảo mật

| Kiểm soát bắt buộc | Bằng chứng                                                                              |
|--------------------|-----------------------------------------------------------------------------------------|
| Password & token   | Identity hash; JWT kiểm issuer/audience/expiry; refresh hash; test reuse.               |
| Authorization      | Ownership check và role tại server; test truy cập chéo và privilege escalation.         |
| Secret & network   | Không commit .env; production từ chối cấu hình mặc định; DB và /internal chỉ private.   |
| Web security       | HTTPS, CORS allowlist, CSRF với cookie, CSP, truy vấn tham số hóa, giới hạn body.       |
| Payment            | Sandbox, chữ ký webhook, kiểm amount/currency, không lưu dữ liệu thẻ.                   |
| Privacy            | Chỉ thu dữ liệu cần thiết, ẩn PII trong log; chính sách xóa/ẩn danh phù hợp lịch sử vé. |
| Supply chain       | CI scan secret/dependency/image; container non-root khi khả thi.                        |

# 15. Kiểm thử và bằng chứng

## Bộ kiểm thử

Unit: state machine, giá, hạn giữ, token. Integration: PostgreSQL thật qua Testcontainers, outbox và webhook giả. E2E: Playwright hoặc tương đương. Load: k6 từ máy khác, ghi cấu hình, thời lượng, throughput, p95, lỗi và số liệu trước/sau. Fault test: dừng container có kiểm soát.

README phải có sơ đồ, lệnh chạy, luồng demo, link ADR, OpenAPI, kết quả test, dashboard, giới hạn hệ thống và chi phí thực tế. Không công bố mục tiêu như số đo. Ước lượng năng lực theo workload 20 người dùng đồng thời (mục 20), hiệu chỉnh theo CPU, RAM, DB và độ trễ; không cam kết quy mô khi chưa benchmark.

## Kịch bản demo tổng hợp

Admin tạo nhà xe, tuyến, xe, Driver và Employee; tạo chuyến và phân công. User tìm chuyến và mua vé sandbox; Employee bán thêm một vé tại quầy, mở boarding và check-in. Driver xem manifest, cập nhật khởi hành và hoàn thành. Admin xem doanh thu và audit. Thử tài khoản khác nhà xe, QR lặp và webhook lặp để chứng minh các ràng buộc.

## Definition of Done

PR đã review; unit/integration test pass; OpenAPI, migration và tài liệu cập nhật; kiểm tra role và ownership; demo được bằng dữ liệu seed. Mục tiêu phát hành demo: 20 người dùng đồng thời trong 15 phút, p95 API dưới 500 ms, lỗi hệ thống dưới 1%, không bán trùng ghế hoặc xử lý thanh toán trùng (mục 20). Đây là mục tiêu, không phải số đo đã đạt.

## Mục tiêu phát hành

Compose một lệnh, seed có dữ liệu bốn role, HTTPS, CI build/test/scan, backup/restore, dashboard và README có liên kết bằng chứng. Không công bố số mục tiêu như số đo thật.

# 16–17. Kế hoạch triển khai và checklist

Xem [Implementation Plan, mục 16–17](BusBooking_Implementation_Plan.md).

# 18. Design Patterns và Distributed Architecture (V4)

Đây là yêu cầu kỹ thuật bổ sung cho toàn bộ 15 service và Gateway; không thêm service mới. Mục 4 và 10 vẫn quyết định ownership, route, tên sự kiện và trạng thái nghiệp vụ. Không tạo abstraction chỉ để có tên pattern; ghi ADR nếu lựa chọn khác. Các mẫu dưới đây là thiết kế mục tiêu, chưa phải mã đã chạy.

## 18.1. Pattern, phạm vi và tiêu chí nghiệm thu

| Pattern | Mức | Áp dụng / lý do | Nghiệm thu |
|---|---|---|---|
| Transactional Outbox | Bắt buộc | Mọi service phát integration event quan trọng; tránh dual write | Broker tắt khi commit, bật lại vẫn nhận event |
| Inbox | Bắt buộc | Mọi consumer thay đổi dữ liệu; chống xử lý lặp | Replay 5 lần chỉ một hiệu ứng |
| Saga Orchestration | Bắt buộc | Booking điều phối Trip, Payment, Ticket | Crash từng bước, hội tụ hoặc bù trừ |
| Event choreography | Bắt buộc | Notification, Tracking, Reporting, Audit phản ứng event độc lập | Tắt một consumer không làm rollback nguồn |
| Compensating Transaction | Bắt buộc | Release hold, refund theo trạng thái thực | Retry compensation không hoàn tiền hai lần |
| Idempotency | Bắt buộc | Booking, Payment, Ticket, Dispatch | Cùng key/payload trả cùng kết quả; khác payload trả conflict |
| State Machine / State | Bắt buộc | Trip, Booking, Payment, Ticket, Dispatch, Tracking | Chuyển trạng thái sai trả 409 và không ghi event |
| Database per Service | Bắt buộc | 15 service sở hữu DB riêng | Không query/join trực tiếp DB khác |
| API Gateway / Proxy | Bắt buộc | YARP routing, rate limiting | Gateway và service đều kiểm tra quyền |
| Timeout / Retry / Circuit Breaker | Bắt buộc | HTTP, gRPC và provider; retry hữu hạn với backoff/jitter | Provider lỗi không làm cạn tài nguyên |
| Dead Letter Queue | Bắt buộc | Message poison hoặc vượt retry | Cảnh báo, replay có kiểm soát và giữ eventId |
| Cache-Aside | Bắt buộc ở V3 | Catalog/Trip read model, Redis; không giữ tồn kho chính | Cache mất vẫn đúng dữ liệu; TTL/invalidation có test |
| CQRS | Có chọn lọc | Reporting, Trip search, Booking history | Projection rebuild và đối soát đúng |
| Bulkhead | Nâng cao | Payment/Notification giới hạn concurrency riêng | Một provider chậm không chặn worker khác |
| Optimistic/Pessimistic Concurrency | Bắt buộc | version cho cập nhật; row lock/conditional update tại Trip | 100 request tranh ghế chỉ 1 hold |
| Strategy | Bắt buộc khi có biến thể | Giá, refund, payment provider, waypoint simulation | Thêm policy mới không sửa orchestration |
| Factory Method | Khi cần | Khởi tạo provider theo cấu hình | Provider không hỗ trợ bị từ chối rõ ràng |
| Adapter | Bắt buộc | Sandbox payment, email | Contract test bằng fake provider |
| Abstract Factory | Tùy chọn | Bộ adapter đồng nhất theo provider | Chỉ thêm khi nhiều họ đối tượng liên quan |
| Builder | Tùy chọn | DTO báo cáo/vé phức tạp | Output nhất quán, không tạo object thiếu trường |
| Singleton qua DI | Có chọn lọc | Thành phần stateless/thread-safe | Không giữ DbContext hoặc user state trong singleton |
| Facade / Decorator | Có chọn lọc | Use case phức tạp, logging/cache | Không bỏ qua auth hoặc transaction |
| Composite | Tùy chọn | Nhóm rule phức tạp | Quy tắc kết hợp có test |
| Command / Mediator | Có chọn lọc | Booking, Dispatch, Payment | Handler có một trách nhiệm, không gọi vòng |
| Observer | Có chọn lọc | Domain events nội bộ; integration events qua broker | Event không thay thế transaction nguồn |
| Chain of Responsibility | Bắt buộc | Middleware validation/auth/rate limiting | Thứ tự middleware có integration test |
| Template Method | Tùy chọn | Xuất báo cáo nhiều định dạng | Không bắt buộc dùng inheritance nếu composition đủ |
| Specification | Có chọn lọc | Điều kiện tìm chuyến, phân công, khả dụng | Test rule và SQL translation nếu cần |

## 18.2. Clean Architecture, DDD và cấu trúc code

Áp dụng đầy đủ cho Booking, Trip, Payment, Dispatch và Ticket; service CRUD đơn giản có thể dùng vertical slice trong một project. Domain không phụ thuộc EF, RabbitMQ, HTTP hoặc UI. Application điều phối use case và khai báo port; Infrastructure triển khai port; API là composition root. Dependency Injection, Options validation và Result/ProblemDetails chuẩn hóa. Repository chỉ dùng khi có lợi cho aggregate; EF DbContext đã là Unit of Work, không bọc generic repository hình thức. Domain event nội bộ khác integration event có schema/version; chỉ integration event cần outbox khi vượt ranh giới service. Không đưa entity dùng chung vào thư viện contracts.

```text
BookingService/
  BookingService.API/              # endpoints, middleware, composition root
  BookingService.Application/      # feature slices, Commands, Queries, Validators, Ports
  BookingService.Domain/           # Aggregates, ValueObjects, Policies, DomainEvents
  BookingService.Infrastructure/   # EF Core, Messaging, Consumers, Sagas, Outbox/Inbox
  BookingService.Tests/            # Unit, Integration, Architecture
```

Architecture test: Domain không tham chiếu Infrastructure/API; service không tham chiếu DbContext hoặc entity nội bộ service khác. Test và PR review phải chứng minh ranh giới. Event Sourcing ngoài phạm vi.

## 18.3. Transactional Outbox / Inbox – hợp đồng triển khai

1. Handler ghi aggregate và integration event trong cùng transaction PostgreSQL. Không gọi broker/provider trong transaction DB. Rollback phải xóa cả thay đổi nghiệp vụ lẫn event chưa commit.
2. Ưu tiên EF Core transactional outbox của MassTransit (bus outbox cho API, consumer outbox cho consumer) nếu phiên bản/giấy phép phù hợp. Dùng migration của thư viện; không tạo thêm publisher song song. Nếu chọn tự triển khai, cần ADR, publisher với lease/row lock, publisher confirm, retry backoff, lưu lỗi và công cụ replay. Không đánh dấu published trước khi broker xác nhận.
3. Consumer dùng inbox theo (consumer_name, message_id), ghi dedupe và hiệu ứng nghiệp vụ cùng transaction; chỉ ACK sau commit. Nếu crash giữa commit và ACK, lần giao lại không sinh hiệu ứng lần hai. Dịch vụ ngoài DB như gửi email/hoàn tiền cần provider idempotency key hoặc đối soát riêng; không tuyên bố exactly-once toàn hệ thống.
4. Envelope gồm eventId, eventType, schemaVersion, occurredAtUtc, aggregateId, aggregateVersion, correlationId, causationId và payload tối thiểu. Không gửi mật khẩu/token/PII dư thừa. EventId ổn định qua retry và replay. Consumer xử lý event cũ theo version, gap thì retry hoặc đọc snapshot từ nguồn; không giả định broker đảm bảo thứ tự toàn cục.
5. Nếu tự triển khai: outbox có id, payload, created_at, attempts, next_attempt_at, lease_until, published_at, last_error; inbox có consumer_name, event_id, processed_at (unique cặp). Đây là logical schema, không thay schema mặc định MassTransit. Index pending và cleanup theo retention đã review; không xóa event chưa gửi. Dedupe retention phải dài hơn cửa sổ replay hoặc có unique constraint nghiệp vụ lâu dài.
6. Metrics: pending count, oldest age, publish failures, consumer retries, DLQ count. Admin replay từ công cụ nội bộ có audit, không mở API công khai. Retry hữu hạn; phân biệt lỗi tạm thời và validation/schema lỗi vĩnh viễn.

```mermaid
flowchart LR
  A[Booking command] --> B[PostgreSQL transaction]
  B --> C[Booking data]
  B --> D[Outbox event]
  D --> E[Publisher after commit]
  E --> F[RabbitMQ]
  F --> G[Consumer transaction: Inbox + business effect]
  G --> H[ACK after commit]
```

Ví dụ: Booking lưu PendingHold và command yêu cầu giữ ghế trong outbox; Trip xử lý lệnh idempotent và phát kết quả. Không yêu cầu thanh toán trước khi Trip xác nhận giữ ghế. BookingConfirmed chỉ phát sau khi ghế được chốt và payment hợp lệ; Ticket phát hành từ event đó.

Test bắt buộc: rollback giữa ghi entity/event; broker tắt sau commit; publisher chết sau broker confirm trước đánh dấu gửi; consumer chết sau commit trước ACK; replay song song; message sai thứ tự; poison message; replay DLQ; mất Redis. Dùng Testcontainers với PostgreSQL/RabbitMQ thật, không chỉ mock.

## 18.4. Booking Saga và compensation

Booking sở hữu Saga instance (correlationId/bookingId unique, state, version, deadline, holdId, paymentId, last_error). MassTransit state machine + PostgreSQL persistence hoặc implementation tương đương qua ADR; lưu state và command tiếp theo nguyên tử bằng outbox. Không giữ distributed DB transaction xuyên service.

| Bước | Lệnh / hiệu ứng | Khi lỗi |
|---|---|---|
| 1 | Tạo PendingHold, yêu cầu Trip giữ ghế | Hết hạn hoặc hết ghế: kết thúc booking thất bại |
| 2 | Trip giữ ghế, Booking AwaitingPayment | TTL hết: Trip release theo holdId; Saga Expired |
| 3 | Payment tạo checkout sandbox, xác minh webhook | Fail/expire: release hold, cancel/expire booking |
| 4 | PaymentSucceeded; yêu cầu Trip commit hold | Hold mất hoặc hết hạn: RefundPending; không giành lại ghế |
| 5 | Trip chốt ghế, Booking Confirmed + outbox | Crash: retry cùng command key, đối soát Trip |
| 6 | Ticket phát hành unique booking_item_id | Retry/DLQ; giữ booking Confirmed, không tự refund chỉ vì lỗi QR |
| 7 | Notification gửi thông báo; Reporting/Audit cập nhật | Retry riêng; không rollback booking |

Compensation cũng là nghiệp vụ có trạng thái, retry, audit. Refund chỉ đánh dấu Refunded sau xác nhận provider; nếu chưa xác nhận giữ RefundPending. Race giữa timeout và payment success xử lý tại Trip bằng conditional commit hold, Saga bằng concurrency version và đối soát. Không cho trạng thái terminal đi lùi khi event muộn; payment muộn vẫn phải được ghi nhận và hoàn tiền nếu không thể cấp ghế. Cancellation sau Confirmed là workflow riêng theo chính sách, phối hợp Ticket void và release ghế hợp lệ. Bảo toàn boarding barrier ở mục 10.

Idempotency HTTP: scope theo actor + operation + key; lưu hash request, response/operationId, trạng thái, expiry. Cùng key khác payload trả 409; concurrent request không tạo hai booking. Provider call dùng key ổn định theo payment/refund operation. Không retry POST không có idempotency. Test crash tại mỗi bước, race expire/confirm, webhook trùng/muộn, compensation fail và khôi phục.

## 18.5. Mapping pattern theo service

| Service | Pattern / ứng dụng |
|---|---|
| Auth | DI, Strategy, Chain of Responsibility, Outbox provisioning/revocation |
| User | Repository khi cần, Specification, Inbox provisioning |
| Catalog | Cache-Aside, Specification, Outbox catalog changes |
| Trip | State Machine, Pricing Strategy, Outbox/Inbox, row lock tồn kho |
| Booking | Saga orchestration, Command, State Machine, Outbox/Inbox, Idempotency |
| Payment | Adapter, Factory Method khi nhiều provider, Strategy refund, Outbox/Inbox |
| Notification | Adapter, Factory khi cần, event choreography, Inbox, Retry/Bulkhead |
| Fleet | State, Specification, Domain Event, Outbox availability |
| Driver | Specification, State, Inbox provisioning, Outbox availability |
| Employee | State, Specification, Authorization Policy, Inbox, Outbox ShiftClosed |
| Dispatch | Specification, Strategy phân công, Outbox/Inbox, reservation concurrency; Saga nếu workflow nhiều service |
| Ticket | State, Factory khi nhiều format, Inbox, unique ticket/check-in, Outbox |
| Tracking | State, Strategy mô phỏng, Inbox TripDeparted, checkpoint, SignalR sau commit |
| Reporting | CQRS projection, Inbox, Builder/Template Method nếu nhiều định dạng |
| Audit | Inbox, append-only log, event choreography |
| API Gateway | Proxy, Facade/BFF khi cần, rate limiter, timeout/circuit breaker theo downstream |

Pricing Strategy: giá thường, cuối tuần, ngày lễ, khuyến mãi là policy demo có thứ tự ưu tiên rõ; không cộng dồn ngẫu nhiên. Dùng decimal/VND, snapshot giá và policy version tại thời điểm booking; client không tự quyết giá. Adapter payment chỉ sandbox; không nhận thông tin thẻ. Tracking Strategy chỉ mô phỏng, không tích hợp GPS thật.

## 18.6–18.7. Backlog và checklist pattern

Xem [Implementation Plan](BusBooking_Implementation_Plan.md), mục 18.6–18.7.

# 19. gRPC – giao tiếp đồng bộ giữa Microservices (V5)

## 19.1. Quyết định và phạm vi

Bắt buộc từ V1 cho các RPC nội bộ được chọn. Không thay toàn bộ REST hoặc RabbitMQ bằng gRPC. Không tạo thêm microservice chỉ để chạy gRPC. Các service nghiệp vụ giữ nguyên quyền sở hữu database và kiểm tra quyền tại nguồn. So sánh REST/JSON, gRPC/Protobuf và messaging theo latency, coupling, khả năng phục hồi, công sức vận hành; ghi ADR D19. Đo thực tế trước khi khẳng định gRPC nhanh hơn.

| Kênh | Sử dụng | Ví dụ |
|---|---|---|
| REST/HTTPS qua YARP | Frontend Angular, API công khai, webhook | Tìm chuyến, tạo booking, webhook sandbox |
| gRPC unary qua HTTP/2 | Truy vấn nội bộ cần kết quả ngay; một số lệnh đồng bộ có idempotency | Lấy snapshot chuyến, kiểm tra quyền truy cập vé |
| RabbitMQ + MassTransit | Lệnh Saga, integration event, công việc bền vững | ReserveSeats, PaymentSucceeded, BookingConfirmed, TripDeparted |
| SignalR | Đẩy thông tin realtime tới frontend | Vị trí xe mô phỏng, trạng thái booking |

Không triển khai gRPC-Web hoặc streaming trong MVP. Angular không gọi trực tiếp gRPC. Không thay SignalR hoặc GPS Simulation.

## 19.2. Tech stack và cấu trúc contract

- ASP.NET Core gRPC server (`Grpc.AspNetCore`), `Grpc.Net.ClientFactory`/`Grpc.Net.Client`, `Google.Protobuf`, `Grpc.Tools` (build-time); kiểm tra tương thích target framework và khóa phiên bản qua NuGet.
- Protocol Buffers proto3, generated C# stubs; package có version, ví dụ `busbooking.trip.v1`.
- Kestrel HTTP/2 cho RPC; Docker Compose private network và DNS service name; dùng cổng nội bộ riêng đề xuất 50051 trên mỗi container, không publish host port. HTTP/2 cleartext chỉ ở local development; môi trường triển khai dùng TLS, danh tính service và xác thực quyền.
- `contracts/grpc/<service>/v1/*.proto` là nguồn hợp đồng; shared project chỉ chứa generated contracts, không chia sẻ entity, DbContext hoặc business logic. CI compile proto, kiểm tra tương thích với contract trước; không đổi/reuse field number, reserve field đã xóa; thay đổi breaking tạo v2.
- Server adapter chuyển request thành application command/query; client adapter triển khai application port. Không để Domain phụ thuộc gRPC. DI quản lý channel/client; không tạo channel mới mỗi request.

## 19.3. Mapping RPC nội bộ theo nghiệp vụ

| Caller → Owner | RPC đề xuất | Phase |
|---|---|---|
| Trip → Catalog | GetRouteSnapshot | V1 |
| Booking → Trip | GetTripSnapshot, GetSeatAvailability, GetHoldStatus | V1 |
| Payment → Booking | GetPayableBooking | V1 |
| Ticket → Booking | GetBookingSnapshot (kiểm tra/khôi phục) | V1 |
| Dispatch → Fleet | GetVehicleEligibility | V2 |
| Dispatch → Driver | GetDriverEligibility | V2 |
| Dispatch → Trip | GetTripSnapshot | V2 |
| Ticket → Employee | GetEmployeeScope (khi cần xác thực ca) | V2 |
| Trip → Dispatch | GetAssignmentSnapshot | V2 |
| Tracking → Ticket | CheckTripAccess (User có vé hợp lệ) | V3 |
| Tracking → Trip | GetTripSnapshot (recovery) | V3 |

HoldSeats, CommitHold, ReleaseHold và RequestRefund là hợp đồng nghiệp vụ nội bộ; mặc định Saga gửi command bền vững qua RabbitMQ và nhận event kết quả. Nếu có use case đồng bộ riêng, gRPC adapter gọi cùng application handler với operationId và cùng quy tắc idempotency; không gửi cả RPC lẫn message cho cùng bước Saga. Kiểm tra eligibility chỉ là snapshot, không thay thế reservation và transaction chống tranh chấp tại owner. Notification, Reporting, Audit ưu tiên event/projection; không ép mọi service có gRPC server nếu không có caller. Auth xác thực JWT tại mỗi service bằng public key/config phù hợp; không gọi Auth cho mọi request.

## 19.4. Ví dụ contract Trip (đề xuất, chưa triển khai)

```protobuf
syntax = "proto3";
package busbooking.trip.v1;
option csharp_namespace = "BusBooking.Contracts.Trip.V1";
import "google/protobuf/timestamp.proto";

service TripQuery {
  rpc GetTripSnapshot (GetTripSnapshotRequest) returns (TripSnapshot);
}
message GetTripSnapshotRequest {
  string trip_id = 1;
}
message TripSnapshot {
  string trip_id = 1;
  string operator_id = 2;
  google.protobuf.Timestamp departure_at = 3;
  string status = 4;
  int64 version = 5;
}
```

UUID biểu diễn bằng string và validate phía server; timestamp UTC; giá tiền nếu bổ sung dùng integer minor units + currency, không dùng float. Không truyền dữ liệu cá nhân không cần thiết. Các proto khác phải định nghĩa request/response, quyền caller, semantics lỗi, deadline và idempotency trước khi code.

## 19.5. Reliability, security và observability

- Deadline truy vấn nội bộ mặc định đề xuất 2 giây, điều chỉnh theo đo tải; propagate cancellation và deadline còn lại. Tránh chuỗi RPC sâu và gọi vòng tròn. Không retry vô hạn.
- Chỉ retry lỗi tạm thời (`UNAVAILABLE`, theo chính sách) với backoff/jitter, tối đa 2 lần retry trong deadline; mutation chỉ retry nếu có operationId bền vững và dedupe transaction. DeadlineExceeded không chứng minh mutation thất bại; đọc trạng thái operation hoặc đối soát trước khi bù trừ.
- Mapping lỗi: InvalidArgument → HTTP 400, Unauthenticated → 401, PermissionDenied → 403, NotFound → 404, AlreadyExists/Aborted → 409 khi phù hợp nghiệp vụ, Unavailable → 503, DeadlineExceeded → 504 tại REST adapter. FailedPrecondition ánh xạ theo hợp đồng nghiệp vụ. Không lộ stack trace.
- Circuit breaker và giới hạn concurrency theo dependency. Không dùng cache cũ để quyết định bán ghế, hoàn tiền hoặc cấp quyền. Khi RPC bắt buộc lỗi, trả lỗi rõ hoặc giữ Saga pending, không giả thành công.
- Xác thực service-to-service bằng credential riêng có audience/scope, TLS khi triển khai; mTLS là nâng cao. Actor context từ nguồn đáng tin, kiểm tra tenant/ownership ở owner; không tin metadata role tùy ý do client gửi. Không log token hay PII. Private network không thay thế authorization.
- OpenTelemetry trace propagation qua gRPC metadata, HTTP và RabbitMQ; metrics latency p95, status code, timeout, retry, circuit state theo method; không gắn tripId/userId vào metric labels.
- gRPC health check nội bộ; liveness không phụ thuộc toàn bộ downstream. Không public reflection ở môi trường triển khai. giới hạn message size và concurrent calls.

## 19.6. Acceptance criteria và backlog gRPC

Xem [Implementation Plan](BusBooking_Implementation_Plan.md), mục 19.6.

# 20. Deployment, Scalability & Demo Release (V6 FINAL)

## 20.1. Quyết định chốt

- Hosting: máy tính cá nhân Windows, Docker Desktop (hoặc Docker Engine trên Linux) + Docker Compose; Cloudflare Quick Tunnel miễn phí, không cần VPS hoặc tên miền mua riêng. Đây là tunnel tới máy đang chạy, không phải dịch vụ hosting compute. Không cam kết uptime hay URL cố định; máy ngủ/tắt hoặc mất mạng thì demo ngừng.
- Giữ đủ 15 microservices, 4 role, YARP, gRPC, RabbitMQ/MassTransit, Saga, Outbox/Inbox, GPS Simulation, Redis và SignalR theo phạm vi các mục trước. MinIO chỉ bật khi chức năng lưu file thực sự cần; không public console. Không thu GPS thật, không nhận tiền thật, không nhập dữ liệu cá nhân thật.
- Mục tiêu chi phí hosting 0 đồng/tháng, không tính điện, Internet, phần cứng và chi phí phát sinh nếu tự chọn dịch vụ ngoài hạn mức. Không thuê Oracle/VPS, không dùng Coolify, Kubernetes, Helm, PgBouncer, HA đa máy hay autoscaling.
- Một replica mỗi service; một PostgreSQL instance với 15 database logic, 15 tài khoản DB quyền tối thiểu; các service chỉ truy cập DB thuộc sở hữu của mình. Redis không quyết định ghế. Dùng named volumes cho dữ liệu bền vững.
- Mục tiêu 20 concurrent users, không phải 20 request/s cố định. Các ngưỡng mục 20 thay thế mục tiêu tải cũ; test tranh ghế 100 request vẫn là test tính đúng đắn độc lập.

## 20.2. Kiến trúc mạng

```mermaid
flowchart TD
    U[Admin / User / Driver / Employee] -->|HTTPS| CF[Cloudflare Quick Tunnel]
    CF --> CT[cloudflared trên host]
    CT -->|localhost:8080| N[Nginx: ingress duy nhất]
    N -->|Static files| FE[Angular build]
    N -->|REST / WebSocket| G[YARP Gateway]
    G --> S[15 microservices trong Docker private network]
    S <-->|gRPC HTTP/2 nội bộ| S
    S <--> MQ[RabbitMQ + MassTransit]
    S --> DB[PostgreSQL: 15 database logic]
    S --> R[Redis]
    S --> M[Monitoring nội bộ]
```

Nginx phục vụ Angular SPA (fallback index.html chỉ cho route giao diện) và proxy các route API, auth, webhook, SignalR được allowlist tới YARP. Không dùng blanket proxy mọi route; /internal, gRPC, metrics, Swagger admin và console không public. Cổng Nginx trên host bind 127.0.0.1:8080; Gateway dùng cổng 8080 riêng trong container, không publish trùng host. Frontend dùng relative URLs cùng origin; không hardcode localhost, không cần CORS wildcard. WebSocket upgrade, timeout hữu hạn và reconnect có backoff; SignalR ưu tiên WebSocket, Long Polling dự phòng, tắt SSE. gRPC chỉ nội bộ, giữ yêu cầu TLS và xác thực service mục 19. Thiết lập forwarded headers chỉ tin proxy đã cấu hình, cookie Secure/HttpOnly/SameSite phù hợp và kiểm tra CSRF.

## 20.3. Công nghệ và cấu hình

| Thành phần | Chốt sử dụng |
|---|---|
| Public access | cloudflared / Cloudflare Quick Tunnel |
| Reverse proxy | Nginx, static Angular, WebSocket |
| API Gateway | YARP |
| Runtime | Docker Desktop/Engine + Compose |
| CI | GitHub Actions: lint, build, test, scan |
| Registry | GHCR nếu cần, trong hạn mức miễn phí; local build là phương án mặc định không cần registry |
| Database | PostgreSQL 16, một instance, 15 DB logic |
| Messaging / cache | RabbitMQ, MassTransit, Redis |
| Observability | Prometheus, Grafana, OpenTelemetry nội bộ |
| Load test | k6, Playwright cho UI/realtime |

Máy host đề xuất 4 core CPU và 16 GB RAM nếu có; đây là giả định khởi điểm, chưa xác minh cấu hình máy người dùng. Đo idle RAM của 15 service và hạ tầng; kiểm tra CPU, disk, RAM và mạng khi 20 VU chạy. Giới hạn log, dữ liệu lịch sử GPS, pool Npgsql, consumer concurrency, retry và kích thước hàng đợi. Dùng Compose profiles cho công cụ tùy chọn; không bỏ service nghiệp vụ chỉ để đạt tải. Không tăng replica trước khi xác định bottleneck. Health check live/ready, restart policy, graceful shutdown và backup/restore theo mục 14. Dashboard không công khai.

## 20.4. Quy trình triển khai

Xem [Implementation Plan](BusBooking_Implementation_Plan.md), mục 20.4.

## 20.5. Performance acceptance criteria

| Chỉ số | Mục tiêu nghiệm thu |
|---|---|
| Smoke | 1–2 VU, tất cả luồng chính hoạt động |
| Load | 20 VU trong 15 phút sau ramp-up |
| Throughput | 10–20 HTTP req/s tham khảo tùy think time; ghi số thực đo |
| API latency | p95 < 500 ms với API nội bộ hệ thống, đo riêng qua tunnel; không tính thời gian người dùng thao tác hay chờ provider |
| System error rate | < 1% lỗi 5xx, timeout, lỗi kết nối; ghi riêng 409 hết ghế và các lỗi nghiệp vụ dự kiến |
| Concurrency correctness | 100 request local tranh cùng ghế, chỉ một hold hợp lệ; 0 ghế bán trùng, 0 giao dịch trùng |
| Realtime | 20 kết nối theo dõi thử nghiệm; marker cập nhật theo tick 5 giây, reconnect lấy latest, stale khi mất cập nhật |
| Stress | 50 VU local, điểm cộng; dừng khi tài nguyên không an toàn hoặc dữ liệu sai |
| Resource | Không OOM, không backlog tăng vô hạn; báo cáo CPU, RAM, disk, DB pool, broker backlog |

Workload tham khảo: 12 User, 3 Employee, 3 Driver, 2 Admin; dùng tài khoản seed riêng, think time 1–5 giây, phân bố tìm chuyến, xem ghế, booking, check-in, dashboard và tracking theo quyền. Dùng fixture đủ ghế để đo latency bình thường; test tranh ghế riêng. Đo baseline local rồi kiểm tra 20 VU qua tunnel trên môi trường được phép, không stress Cloudflare/shared infrastructure; ghi cấu hình máy, commit, thời điểm, URL loại nào, request rate, p50/p95/p99, lỗi và tài nguyên. Nếu không đạt, báo cáo số thật, tối ưu query/index, cache-aside, giới hạn worker/pool và đo lại. Không công bố đã chịu tải 20 người khi chưa test.

## 20.6. Checklist bàn giao

Xem [Implementation Plan](BusBooking_Implementation_Plan.md), mục 20.6.

Tham chiếu triển khai: https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/do-more-with-tunnels/trycloudflare/ ; https://docs.docker.com/compose/ ; https://grafana.com/docs/k6/ . Kiểm tra tài liệu chính thức và hạn mức tại thời điểm triển khai.

## Nguồn và giới hạn

Repository: https://github.com/ngok0495-beep/CV. Hiện trạng dựa trên ghi nhận README, cây thư mục và docker-compose.yml trong bản kỹ thuật ngày 03/12/2026.

Hợp nhất BusBooking_Technical_Plan.docx, BusBooking_Role_Technical_Plan.docx và BusBooking_Expanded_Role_Plan.docx. Không đưa nghiệp vụ ngoài hệ thống bus vào tài liệu.

Chưa audit lại source, build hoặc chạy kiểm thử. Kế hoạch theo giai đoạn, phạm vi Admin/Employee theo nhà xe, TTL giữ ghế 10 phút và các service mới là đề xuất cần review. Chưa thay đổi GitHub.


**Lịch sử V3.0:** Cập nhật từ Master Plan V2 theo yêu cầu demo GPS Simulation; giữ nguyên 15 microservices, Gateway, bốn role và roadmap theo giai đoạn. Chưa sửa source hoặc chạy test. Các cấu hình mô phỏng là đề xuất.

**Lịch sử V4.0:** Giữ nguyên 15 service và 4 role; bổ sung mục 18 về pattern, chuẩn hóa RabbitMQ/Outbox/Inbox từ V1, mở rộng Simulation manual/scheduled start. Redis Cache-Aside thuộc V3; CQRS, GoF và Clean Architecture áp dụng có chọn lọc. Không thay đổi source GitHub, chưa chạy build hoặc test.


**Lịch sử V5.0:** Bổ sung gRPC nội bộ từ V1, ADR D19, contract proto, mapping RPC, security, resilience và checklist theo roadmap theo giai đoạn. Giữ 15 service, REST frontend, RabbitMQ Saga/Outbox/Inbox, SignalR và GPS Simulation. Đây là thiết kế đề xuất; chưa sửa source hoặc chạy build/test.

**Lịch sử V6.0 FINAL:** Chốt Cloudflare Quick Tunnel + local Docker Compose, Nginx, mục tiêu 20 concurrent users, ngân sách hosting 0 đồng, ADR D20–D22, cập nhật mục tiêu hiệu năng và roadmap. Giữ 15 service, 4 role, toàn bộ pattern và gRPC từ V5. Chưa triển khai, chưa xác minh cấu hình máy, chưa chạy load test hoặc thay đổi repo.

## Phụ lục Phase 0: runtime và messaging (2026-12-04)

Theo quyết định triển khai Phase 0, runtime backend, shared libraries, test và Gateway chuyển từ .NET 9 đã hết hỗ trợ sang **.NET 10 LTS** theo [chính sách hỗ trợ của Microsoft](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core). `global.json` khóa SDK 10.0.404; Docker dùng SDK 10.0.404 và ASP.NET Core Runtime 10.0.15. Các project dùng `net10.0`, ASP.NET Core/EF Core 10.0.15, Npgsql 10.0.4. Lý do là nhận bản vá hỗ trợ và giữ tương thích EF/Npgsql trên cùng major; không thay ownership, API contract, database hay kiến trúc 15 microservices + 1 Gateway.

YARP 2.3.0 là bản NuGet ổn định mới nhất được kiểm tra; gRPC 2.85.0 và Google.Protobuf 3.36.2 được build và chạy RPC mẫu HTTP/2 giữa Trip và Catalog trên Compose. SignalR nằm trong ASP.NET Core 10 shared framework; repo hiện chưa có Hub nên kiểm thử runtime cho Tracking/SignalR vẫn thuộc Phase 11. MailKit và các thư viện hiện có được restore/build trên `net10.0`; các tích hợp nghiệp vụ chưa có test ở Phase 0 không được coi là đã nghiệm thu.

RabbitMQ/MassTransit vẫn là lựa chọn cho Saga, transactional outbox/inbox và idempotency. [D04](decisions/D04-messaging-and-outbox.md) khóa MassTransit **8.5.12, Apache-2.0** trong project kiểm tra tương thích với .NET 10, EF Core 10, PostgreSQL và RabbitMQ. Không dùng MassTransit v9 yêu cầu license. Luồng HTTP outbox hiện tại giữ nguyên cho đến khi có migration và fault test ở phase tương ứng; không chạy hai publisher trên cùng event stream. Hỗ trợ v8 kết thúc 31/12/2026 theo nhà phát hành, cần quyết định bảo trì trước khi phát hành.

Mục tiêu 4 role, GPS Simulation, Cloudflare Quick Tunnel miễn phí, 20 người dùng đồng thời và lộ trình Phase 0–15 không đổi. Phase 0 đã đạt các tiêu chí của bảng kế hoạch sau [GitHub Actions run 47299084957](https://github.com/ngok0495-beep/CV/actions/runs/47299084957); bằng chứng triển khai và giới hạn nghiệm thu tại [audit Phase 0](audits/phase-0.md). Phase 1 cần xác nhận riêng.

## Ghi chú triển khai Phase 1 (2026-12-04)

Sau khi người dùng xác nhận, Auth/User triển khai các hợp đồng A0 và S01/S02 bằng migration không xóa dữ liệu. Auth phát access JWT 15 phút, lưu hash refresh token 30 ngày, xoay token khi dùng, thu hồi cả family khi token cũ được dùng lại, và thu hồi phiên khi logout hoặc khóa tài khoản. Email verification và reset dùng token một lần chỉ lưu hash; Mailpit chỉ nằm trong mạng demo nội bộ. Đăng ký công khai chỉ tạo User, Admin seed bằng lệnh nội bộ và có thể cấp Driver/Employee bằng mật khẩu tạm phải đổi. User API xác minh phiên với Auth trước khi đọc/sửa hồ sơ. [GitHub Actions run 47331825930](https://github.com/ngok0495-beep/CV/actions/runs/47331825930) đã xác minh Phase 1; chi tiết ở [audit Phase 1](audits/phase-1.md). Mục tiêu ownership theo operator ở Driver/Employee vẫn chờ service tương ứng trong roadmap. Người dùng đã cho phép bắt đầu Phase 2.

## Ghi chú triển khai Phase 2 (đã nghiệm thu)

Catalog lưu `routes.version`, `routes.is_active`, `buses.version` và cấp snapshot tuyến/xe/sơ đồ ghế qua gRPC nội bộ có API key, deadline và cancellation. Trip tạo chuyến qua Admin có kiểm tra phiên Auth, lấy snapshot từ Catalog, tính giờ đến từ thời lượng tuyến, tạo ghế và giá VND nguyên trên server trong một giao dịch, ghi outbox và dùng exclusion constraint PostgreSQL chống lịch xe chồng lấn. Route thay đổi sau đó không sửa snapshot chuyến. `GET /trips/search` và `/trips/{id}/seats` công khai qua Gateway. Migration thêm cột nullable, worker backfill chuyến cũ mà không đổi trạng thái ghế. Xe/sơ đồ ghế tạm ở Catalog cho đến Phase 6 Fleet theo ownership đã thống nhất; Phase 3 mới triển khai hold. [GitHub Actions run 47336494725](https://github.com/ngok0495-beep/CV/actions/runs/47336494725) đã pass; [audit Phase 2](audits/phase-2.md) ghi kết quả thử nghiệm và trạng thái nghiệm thu.

## Ghi chú triển khai Phase 3 (đã nghiệm thu)

Trip là owner của ghế và hold: PostgreSQL transaction khóa các hàng ghế, tạo hold 10 phút, trả giá VND nguyên từ snapshot; 100 request tranh một ghế chỉ một hold hợp lệ trong bài kiểm tra cục bộ. HoldSeats, GetHoldStatus, ReleaseHold, CommitHold chạy qua HTTP/2 gRPC nội bộ, yêu cầu API key, deadline phía caller và operation ID ổn định; cùng operation ID khác payload bị từ chối. Booking ghi PENDING_HOLD, saga state và idempotency key trong một transaction, thử lại RPC không rõ kết quả cùng operation ID, rồi chuyển AWAITING_PAYMENT và ghi outbox cùng transaction với booking items. Worker Trip nhả ghế hết hạn, worker Booking đối soát và chuyển EXPIRED; không dùng Redis làm nguồn sự thật. [D23](decisions/D23-phase3-hold-coordination.md) mô tả adapter đồng bộ thuộc phạm vi cho phép của mục 19.3; MassTransit v8/RabbitMQ vẫn là quyết định D04 cho messaging bất đồng bộ. CommitHold chưa được nối với thanh toán ở Phase 3; AWAITING_PAYMENT không chứng minh thanh toán. [Audit Phase 3](audits/phase-3.md) ghi bằng chứng nghiệm thu; [CI run 47376550577](https://github.com/ngok0495-beep/CV/actions/runs/47376550577) đã pass.

## Ghi chú triển khai Phase 4 (đã nghiệm thu)

Payment cung cấp hosted checkout mô phỏng, không nhận dữ liệu thẻ. Booking chỉ tạo checkout cho User sở hữu đơn đang AWAITING_PAYMENT; giá VND lấy từ hold do Trip tính. Mock provider gửi webhook HMAC-SHA256 có timestamp, event ID, transaction reference, amount và currency; Payment kiểm tra chữ ký, chống lặp và ghi thanh toán cùng outbox trong một PostgreSQL transaction. Booking lưu inbox và sự kiện chờ xử lý trước khi worker chốt hold qua gRPC; sau khi Trip xác nhận, Booking chuyển CONFIRMED. Thanh toán đến sau khi hold mất được bù trừ bằng refund idempotent, trạng thái REFUND_PENDING rồi REFUNDED; Phase 5 mới phát hành Ticket. [D24](decisions/D24-phase4-sandbox-payment.md) ghi quyết định và [audit Phase 4](audits/phase-4.md) ghi bằng chứng; [GitHub Actions run 47381048059](https://github.com/ngok0495-beep/CV/actions/runs/47381048059) đã pass các test Phase 0–4 và fault recovery; Phase 4 đạt nghiệm thu.
## Ghi chú triển khai Phase 5 (đã nghiệm thu)

Booking cung cấp gRPC V1 nội bộ qua HTTP/2 port 50053: Payment gọi `GetPayableBooking` để xác thực chủ đơn, giá và thời hạn hold trước khi tạo checkout; Ticket gọi `GetBookingSnapshot` bằng worker có retry để đối chiếu vé sau khi nhận event. RPC yêu cầu internal API key. Việc cấp vé vẫn dùng inbox/outbox bất đồng bộ; khi Booking tạm ngừng, đối chiếu sẽ thử lại. [CI run 47451609153](https://github.com/ngok0495-beep/CV/actions/runs/47451609153) đã xác nhận cả hai đường RPC.

Ticket là service thứ tám và sở hữu vé/QR trong database riêng. Booking phát `booking.confirmed` cùng transaction với trạng thái CONFIRMED; Ticket nhận qua inbox, unique `booking_item_id` chống cấp trùng và phát `ticket.issued` cùng transaction. QR SVG dùng token HMAC khó đoán, chỉ lưu hash, giới hạn cho User sở hữu và phiên còn hiệu lực. Notification nhận `ticket.issued` thành job idempotent, gửi qua Mailpit nội bộ với retry, không rollback vé. Bài kiểm tra cục bộ đã pass E2E Booking → Ticket, 5 lần replay không tạo thêm vé, Notification dừng/khởi động lại gửi đúng một email. [D25](decisions/D25-ticket-issuance-and-notification.md) và [audit Phase 5](audits/phase-5.md) ghi chi tiết. Luồng nghiệp vụ Payment → Booking → Ticket → Notification đã chuyển sang RabbitMQ/MassTransit v8, phân loại event type với HTTP outbox còn lại. Bài thử cục bộ broker dừng, Ticket bị kill và replay năm event đã pass; [CI run 47451609153](https://github.com/ngok0495-beep/CV/actions/runs/47451609153) đã pass; V1 đạt nghiệm thu.

## Ghi chú triển khai Phase 6 (đã nghiệm thu)

Fleet là service thứ chín, sở hữu xe, sơ đồ ghế và lịch bảo trì trong database riêng. Catalog giữ xe/sơ đồ cũ ở chế độ chỉ đọc để đối soát; Fleet nhập dữ liệu với ID không đổi, có checkpoint và bản sao lưu trước migration. Trip tạo chuyến mới bằng gRPC snapshot từ Fleet; ghế của chuyến đã tạo vẫn là snapshot bất biến trong Trip. PostgreSQL chặn lịch bảo trì chồng nhau, Trip chặn lịch xe chồng nhau. [D26](decisions/D26-fleet-ownership-and-migration.md) và [audit Phase 6](audits/phase-6.md) ghi bằng chứng; [CI run 47455555365](https://github.com/ngok0495-beep/CV/actions/runs/47455555365) đã pass.

## Phase 7 implementation note (2026-12-05)

Driver and Employee are separate services and PostgreSQL owners. Auth provisioning and status events use its transactional outbox; staff services apply them through transactional inboxes with event-time ordering. Operators are assigned by Admin only after validation with Catalog. Driver eligibility checks account status and license expiry. Employee shifts enforce operator equality and a database exclusion constraint on overlaps. Staff routes validate the live Auth session. The private Driver eligibility endpoint is a Phase 8 dependency and must be extended with assignment time and availability checks there. See D27 and the Phase 7 audit. Phase 7 acceptance requires a green CI run.

## Phase 8 Dispatch implementation note (2026-12-05)

Dispatch owns trip assignments and reservation intervals in its own PostgreSQL database. Admin assignment uses Trip, Fleet and Driver private gRPC snapshots, validates one operator and requires an Idempotency-Key UUID. A PostgreSQL exclusion constraint prevents overlap for both DRIVER and VEHICLE resources, while a partial unique index permits one active assignment per Trip. Assignment insert, reservations, history and outbox event commit together. Driver eligibility checks Auth live status, license expiry and unavailability. The Driver assignment list verifies the session and filters by current operator. Phase 9 will add acceptance, decline and reassignment transitions. See D28 and the Phase 8 audit; acceptance still requires green CI.
## Phase 9 Driver lifecycle implementation note (2026-12-05)

Dispatch remains the owner of assignment state, interval reservations and history. Driver acceptance/decline is row-locked and idempotent; decline releases reservations. Dispatch exposes a key-protected private gRPC assignment snapshot. Trip validates JWT, live Auth session, current operator and accepted assignment before state changes. Trip owns the versioned `SCHEDULED → BOARDING → DEPARTED → COMPLETED` lifecycle, with an inbox-projected Ticket boarding closure required before departure. Trip completion reaches Dispatch through transactional outbox/inbox and releases reservations. Ticket owns the Admin open/close boarding barrier until Phase 10 adds Employee check-in. Driver manifest contains only seat, passenger name and ticket status. The responsive dashboard does not collect GPS. See [D29](decisions/D29-driver-trip-lifecycle.md) and [Phase 9 audit](audits/phase-9.md); [CI run 47486505744](https://github.com/ngok0495-beep/CV/actions/runs/47486505744) accepted Phase 9.

## Phase 11 Tracking implementation note (2026-12-06)

Tracking is a separate PostgreSQL owner. Trip `trip.departed` and `trip.completed` events are delivered through RabbitMQ/MassTransit to its transactional inbox, while legacy HTTP consumers continue through a separately acknowledged outbox channel. A worker advances fake route points every three seconds, persists sequence/checkpoint with a row lock and sends SignalR only after commit. It never collects device GPS. Google Routes distance/polyline is optional when a billing-enabled API key is configured; the local demo uses fixed route anchors and a labeled estimate. The accepted Driver alone pauses/resumes; Admin starts/stops and sees logs for all four roles. API and hub verify live Auth plus Ticket/Dispatch/operator scope. Local build, E2E, broker outage/recovery, restart and latency measurements passed; [CI run 48566914672](https://github.com/ngok0495-beep/CV/actions/runs/48566914672) passed; Phase 11 is accepted. See [D31](decisions/D31-tracking-simulation.md) and [Phase 11 audit](audits/phase-11.md).

### Current .NET 10 baseline (2026-12-10)

All 21 C# projects target `net10.0`. `global.json`, GitHub Actions and every .NET Docker build stage pin SDK 10.0.405; service/probe runtime stages pin 10.0.16. `scripts/check-dotnet10.mjs` checks the complete tree in CI. This current baseline supersedes the historical Phase 0 version numbers in this document.
