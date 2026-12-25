# Bus booking microservices

## Trạng thái triển khai

Hai tài liệu yêu cầu hiện hành là [`docs/BusBooking_Technical_Specification.md`](docs/BusBooking_Technical_Specification.md) và [`docs/BusBooking_Implementation_Plan.md`](docs/BusBooking_Implementation_Plan.md). Phase 0 đã đạt nghiệm thu trên nhánh `phase0/dotnet10`, Phase 1 Auth/User trên `phase1/auth-user` với [CI run 47331825930](https://github.com/ngok0495-beep/CV/actions/runs/47331825930), và Phase 2 Catalog/Trip trên `phase2/catalog-trip` với [CI run 47336494725](https://github.com/ngok0495-beep/CV/actions/runs/47336494725). Bằng chứng ở [`docs/audits/phase-0.md`](docs/audits/phase-0.md), [`docs/audits/phase-1.md`](docs/audits/phase-1.md) và [`docs/audits/phase-2.md`](docs/audits/phase-2.md). Repository hiện có 15 service backend. Backend và Gateway dùng .NET 10 LTS; Angular Material shell, Nginx, RabbitMQ, Redis, OpenAPI và proto v1 chạy trong stack demo cục bộ. Lộ trình vẫn là 15 microservices + Gateway qua Phase 0–15, 4 role, GPS Simulation, SignalR, Cloudflare Tunnel miễn phí và mục tiêu 20 người dùng đồng thời. Phase 3 Booking/giữ ghế đã nghiệm thu qua [CI run 47376550577](https://github.com/ngok0495-beep/CV/actions/runs/47376550577); xem [audit Phase 3](docs/audits/phase-3.md). Phase 4 Payment/Saga đã nghiệm thu qua [CI run 47381048059](https://github.com/ngok0495-beep/CV/actions/runs/47381048059); xem [audit Phase 4](docs/audits/phase-4.md). Phase 5 Ticket/Notification đã nghiệm thu qua [CI run 47451609153](https://github.com/ngok0495-beep/CV/actions/runs/47451609153); xem [audit Phase 5](docs/audits/phase-5.md). Phase 6 Fleet đã nghiệm thu qua [CI run 47455555365](https://github.com/ngok0495-beep/CV/actions/runs/47455555365); Phase 7–13 đã nghiệm thu; xem audit Phase 11 và CI run 48572803431.

`compose.demo.yml` là stack riêng để diễn tập kiến trúc đích, dùng một PostgreSQL với các database logic riêng cho service và chỉ công khai Nginx trên `127.0.0.1:8080`. Mailpit phục vụ email thử nghiệm chỉ trong mạng nội bộ; không có cổng host. Stack không dùng lại hoặc xóa volume của `docker-compose.yml`. Sao chép `.env.demo.example` thành `.env.demo`, điền giá trị ngẫu nhiên khác nhau cho từng secret (bao gồm `MOCK_PAYMENT_SECRET` và `TICKET_QR_SECRET` dài ít nhất 32 ký tự), rồi chạy `docker compose --env-file .env.demo -f compose.demo.yml config -q` và `docker compose --env-file .env.demo -f compose.demo.yml up -d --build`. Kiểm tra ingress bằng `powershell -File scripts/smoke-phase0.ps1`. File `.env.demo` hiện tại do Agent tạo bằng giá trị ngẫu nhiên và đã được Git bỏ qua. Không mở Cloudflare Tunnel trước khi kiểm tra port isolation cho môi trường triển khai thực tế.

YARP chỉ công khai các route nghiệp vụ được cấu hình trong Gateway; Nginx chặn đường nội bộ, gRPC và hạ tầng dữ liệu. Các service dùng outbox/inbox để xử lý sự kiện bền vững; Trip gửi sự kiện khởi hành và hoàn tất qua RabbitMQ/MassTransit cho Tracking, đồng thời giữ kênh HTTP cho consumer hiện có. Hợp đồng HTTP/gRPC nằm trong `contracts/`. Xem audit từng phase và [audit Phase 11](docs/audits/phase-11.md) để biết quyền truy cập, migration và bài kiểm tra tương ứng.

## Giao diện đăng nhập trong Compose phát triển

Sau khi chạy Docker Compose phát triển, mở `http://localhost:3001/` để đăng nhập. Giao diện gọi `POST /auth/login`, xác thực bằng Bearer token qua `GET /auth/me`, làm mới phiên bằng `POST /auth/refresh`, rồi chuyển đến `/home.html`. Nút **Đăng xuất** gọi `POST /auth/logout` để thu hồi family và xóa token trong tab. Trên HTTP cục bộ, refresh token được trả bằng JSON và giữ tạm trong `sessionStorage`; khi Auth nhận HTTPS, refresh token được đặt trong cookie `Secure`, `HttpOnly`, `SameSite=Strict`. Phiên đăng nhập hết hạn sau 1 giờ tính từ lúc đăng nhập; refresh token xoay vòng nhưng không kéo dài mốc này. Auth/User kiểm tra trạng thái phiên đối với route hồ sơ. Trang chính vẫn dùng `/api/locations` và `/api/trips/search` như trước.

Toàn bộ 15 API backend và Gateway dùng ASP.NET Core 10 và C#. `global.json` khóa SDK 10.0.405; Dockerfile dùng runtime 10.0.16. Mỗi service có Dockerfile và database PostgreSQL logic riêng, trừ Auth dùng ASP.NET Core Identity để tự tạo bảng trên database mới. Các API CRUD dùng thư viện C# chung trong `shared/Bus.Api`.

Mở `BusBooking.sln` để làm việc với các service hiện có trong .NET SDK. `Gateway` và project kiểm tra MassTransit được build riêng trong workflow Phase 0.

Để mở `BusBooking.sln` trong VS Code, cài .NET SDK 10.0.405 theo `global.json`. Runtime 10 riêng lẻ không đủ cho NuGet restore. Trên Windows có thể dùng `winget install --id Microsoft.DotNet.SDK.10 --exact --version 10.0.405`; sau khi cài, chạy `dotnet --version`, `dotnet restore BusBooking.sln`, rồi reload cửa sổ VS Code nếu cảnh báo cũ còn hiển thị. Docker vẫn là lựa chọn build độc lập:

```powershell
$projectRoot = (Resolve-Path .).Path
docker run --rm --mount "type=bind,src=$projectRoot,dst=/src" --workdir /src mcr.microsoft.com/dotnet/sdk:10.0.405 dotnet build BusBooking.sln -c Release
```

Chạy `node scripts/check-dotnet10.mjs` để xác nhận 23 project, 20 Dockerfile .NET và CI cùng dùng .NET 10; chạy `dotnet build BusBooking.sln` khi SDK 10.0.405 đã có trên máy. Các service dùng NuGet packages Npgsql, MailKit và ASP.NET Core Identity. Xem [audit Phase 24](docs/audits/phase-24.md) về hồ sơ User, khóa ghế Redis và thiết lập Stripe test cục bộ.

Nếu máy không truy cập được NuGet nhưng đã có gói trong cache cục bộ, chạy trong PowerShell:

```powershell
$env:NUGET_PACKAGES = Join-Path $env:USERPROFILE '.nuget\packages'
dotnet restore BusBooking.sln --source $env:NUGET_PACKAGES
dotnet build BusBooking.sln --no-restore
```

```text
CV/
├── auth/          # ASP.NET Core Identity: đăng ký, đăng nhập, JWT
├── user/          # hồ sơ người dùng
├── catalog/       # nhà xe, bến xe, tuyến, xe, sơ đồ ghế
├── trip/          # chuyến và ghế chuyến
├── booking/       # đặt vé
├── payment/       # thanh toán và hoàn tiền
├── notification/  # email và SMS
├── shared/Bus.Api/ # mã CRUD, kiểm tra API key, health
└── docker-compose.yml
```

## Chạy

1. Sao chép `.env.example` thành `.env` và điền mật khẩu riêng, API key, JWT secret ngẫu nhiên. Các biến secret để trống sẽ bị Compose từ chối.
2. Mở Docker Desktop.
3. Chạy `docker compose up --build -d`, rồi kiểm tra bằng `docker compose ps`.

| Service | API | PostgreSQL | Endpoint chính |
| --- | ---: | ---: | --- |
| Auth | 3001 | 5433 | `/auth/register`, `/auth/login`, `/auth/me` |
| Catalog | 3002 | 5434 | `/operators`, `/stations`, `/routes`, `/buses`, `/seat_templates` |
| Trip | 3003 | 5435 | `/trips`, `/trip_seats` |
| Booking | 3004 | 5436 | `/bookings`, `/booking_items` |
| Payment | 3005 | 5437 | `/payments`, `/refunds` |
| Notification | 3006 | 5438 | `/notifications` |
| User | 3007 | 5439 | `/users`, `/users/:id` |

Mỗi API có `GET /health`. Endpoint bảng hỗ trợ `GET /<table>` và `GET /<table>/:id`; Catalog, Trip, Booking, Payment hỗ trợ thêm `POST /<table>` và `PATCH /<table>/:id`. `POST` tạo tài nguyên trả `201 Created` cùng header `Location` trỏ đến tài nguyên mới.

`POST /auth/login` trả JWT ngắn hạn; refresh token xoay vòng qua `/auth/refresh`, phát hiện replay để thu hồi cả family. `/auth/logout` và `/auth/logout-all` thu hồi phiên. `/auth/forgot-password`, `/auth/reset-password`, `/auth/verify-email` dùng token một lần; database chỉ lưu hash token. Admin được seed bằng lệnh nội bộ với `ADMIN_SEED_EMAIL` và `ADMIN_SEED_PASSWORD` do người vận hành cung cấp, sau đó mới được tạo Driver/Employee với mật khẩu tạm phải đổi. Đăng ký công khai chỉ tạo User. Các route hồ sơ User xác minh phiên với Auth qua mạng nội bộ; User chỉ sửa hồ sơ của mình. Gửi access token bằng `Authorization: Bearer <token>`. Các endpoint nội bộ tiếp tục dùng `INTERNAL_API_KEY`.

Auth sở hữu tài khoản, mật khẩu và JWT; User sở hữu hồ sơ. `POST /auth/register` ghi tài khoản và sự kiện `account.registered` trong cùng giao dịch, rồi thử tạo hồ sơ User ngay. Nếu User tạm thời không sẵn sàng, Auth trả `202` và outbox tiếp tục gửi lại; đăng nhập chỉ cấp JWT sau khi hồ sơ đã tồn tại. `JWT_SECRET` cần dài ít nhất 32 byte. Các API giới hạn JSON body ở 64 KB; xung đột khóa duy nhất trả `409 Conflict`.

Notification nhận `POST /notifications` để tạo và gửi email hoặc SMS qua nhà cung cấp được cấu hình bằng biến môi trường. `POST /send` tiếp tục hoạt động cho client cũ. Khi chưa cấu hình nhà cung cấp, API trả `503`.

## Dữ liệu cũ

Volume `user_data` từ bản Node.js cũ không tự chuyển sang `auth_data` và `user_profile_data`. Cần migration trước khi sử dụng dữ liệu cũ; mật khẩu bcrypt cũ không dùng trực tiếp với bộ xác thực mặc định của Identity. Không xóa volume chứa dữ liệu thật. Các file SQL của các service khác chỉ chạy khi tạo volume lần đầu.

## Đồng bộ bằng outbox

Mỗi service có `outbox_events` và `inbox_events` trong database của mình. Lệnh tạo/sửa bản ghi cần đồng bộ và ghi outbox dùng cùng giao dịch. Worker gửi event tới `POST /internal/events`; inbox nhận diện event trùng bằng UUID và cập nhật bảng `service_refs` tại database đích. Nếu service đích tạm thời ngừng, worker thử lại. Khi nâng cấp database đã có dữ liệu, service tạo event bổ sung cho các route, bus, trip, booking, payment và user profile chưa có event. API nội bộ `GET /internal/refs/{source}/{resource}/{id}` cho phép kiểm tra bản sao tham chiếu bằng `x-api-key`.

Luồng hiện tại: Auth → User → Booking; Catalog → Trip → Booking → Payment; Payment → Booking và Notification. Trip kiểm tra route/bus đã đồng bộ, Booking kiểm tra user/trip, Payment kiểm tra booking. Khi event chưa tới, API trả `409` để client thử lại sau. Các database vẫn độc lập; dữ liệu liên service nhất quán sau khi event được xử lý, không dùng khóa ngoại xuyên database.

Để nạp dữ liệu mẫu qua API sau khi `docker compose up --build -d`, chạy trong PowerShell:

```powershell
.\scripts\seed-demo.ps1 -ApiKey $env:INTERNAL_API_KEY
```

Script tạo Catalog, Trip, tài khoản mẫu, Booking và Payment `PENDING`; nó chờ event đồng bộ trước các bước phụ thuộc. Nếu không truyền mật khẩu qua `DEMO_USER_PASSWORD`, script tạo mật khẩu ngẫu nhiên và lưu trong `scripts/.demo-credentials.json` (đã được `.gitignore`). Không dùng trạng thái payment do client cập nhật làm bằng chứng thanh toán thật. Luồng giữ ghế, hết hạn booking và xác nhận thanh toán qua webhook sandbox được mô tả ở Phase 3–5 bên dưới.

## Phase 2: danh mục và tìm chuyến

Demo Compose cho phép Admin đã đăng nhập tạo nhà xe, bến và tuyến qua `POST /admin/operators`, `/admin/stations`, `/admin/routes`; cập nhật tuyến qua `PATCH /admin/routes/{id}`. `POST /admin/trips` nhận `route_id`, `bus_id`, `departure_time` và `base_price` (VND nguyên). Trip lấy snapshot tuyến, xe và sơ đồ ghế qua gRPC nội bộ từ Catalog, tự tính giờ đến, tạo ghế và giá trong cùng giao dịch. PostgreSQL chặn hai chuyến cùng xe trùng giờ. User tìm chuyến không cần đăng nhập qua `GET /trips/search?from=...&to=...&date=YYYY-MM-DD&passengers=1` và xem ghế qua `GET /trips/{id}/seats`.

Schema migration thêm cột snapshot và version, giữ bản ghi cũ; worker Trip bổ sung snapshot cho chuyến lịch sử còn thiếu. Xe và sơ đồ ghế tạm nằm ở Catalog trong Phase 2; ownership sẽ chuyển sang Fleet theo kế hoạch Phase 6. Không có API giữ ghế hoặc thanh toán mới trong Phase 2. Xem [audit Phase 2](docs/audits/phase-2.md) để biết bằng chứng và trạng thái CI.

## Phase 3: giữ ghế và Booking

User đăng nhập gọi `POST /bookings` với `Idempotency-Key` (16–128 ký tự) và JSON gồm `trip_id`, `seats` (1–4 phần tử, mỗi phần tử có `seat_code`, `passenger_name`, `passenger_phone`). Booking lưu `PENDING_HOLD`, gửi operation ID ổn định qua gRPC nội bộ đến Trip; Trip khóa hàng ghế, giữ tất cả hoặc không giữ ghế nào, tính giá từ snapshot và trả hạn giữ 40 phút. Sau khi có hold hợp lệ, Booking chuyển `AWAITING_PAYMENT`; nếu RPC chưa rõ kết quả, trả `202` và worker thử lại cùng operation ID. `GET /bookings/{id}` chỉ cho User sở hữu. Cùng idempotency key và payload trả lại booking cũ; cùng key khác payload trả `409`.

Trip tự nhả ghế khi hold hết hạn; Booking đối soát trạng thái và chuyển `EXPIRED`. `CommitHold` và `ReleaseHold` là RPC nội bộ có kiểm tra hold/booking và idempotency; luồng thanh toán, xác nhận vé và gọi `CommitHold` từ Payment/Booking thuộc Phase 4–5. Không coi `AWAITING_PAYMENT` là đã thanh toán. [D23](docs/decisions/D23-phase3-hold-coordination.md) ghi rõ điều phối bền vững của Phase 3; lựa chọn RabbitMQ/MassTransit v8 trong D04 không đổi.

## Phase 4: thanh toán sandbox và bù trừ

User gọi `POST /bookings/{id}/checkout` khi đơn còn giữ ghế; response trả `checkout_url` ở Stripe Checkout test khi đã cấu hình khóa, hoặc `/sandbox/checkout/{token}` trong chế độ demo nội bộ. Sandbox nội bộ chỉ mô phỏng thanh toán; chế độ Stripe chuyển sang trang Checkout của Stripe và không nhận thông tin thẻ trên BusBooking. `POST /payments/webhooks/mock` nhận webhook có chữ ký HMAC-SHA256 trên chuỗi `<unix timestamp>.<raw JSON body>` bằng `MOCK_PAYMENT_SECRET`, với các header `x-mock-timestamp` và `x-mock-signature` dạng hex. Chữ ký và amount/currency được xác minh trước khi ghi provider event. Không đưa secret vào URL, frontend hay Git. `GET /payments/{id}` yêu cầu JWT của chủ thanh toán còn phiên hiệu lực.

Trên web, nút **Đặt ghế** tạo đơn và tự chuyển cùng tab sang checkout thử nghiệm. Ghế chuyển sang `HELD` tối đa 40 phút trong khi chờ thanh toán. Nút xác nhận tại checkout quay về trang đơn; giao diện đọc lại Booking/Payment và chỉ hiện ghế đã xác nhận khi Booking chuyển `CONFIRMED` và Trip chuyển ghế sang `BOOKED`. Khách quay lại khi chưa thanh toán có thể mở lại checkout nếu hold còn hạn. Khi có khóa Stripe test trong `.env.demo`, nút này mở Stripe Checkout; Stripe webhook đã xác thực mới ghi thanh toán thành công. Nếu không có khóa, checkout sandbox nội bộ vẫn hoạt động. Xem [audit Phase 21](docs/audits/phase-21.md) và [audit Phase 22](docs/audits/phase-22.md).

Booking xử lý event qua inbox và worker bền vững, chốt hold ở Trip trước khi chuyển `CONFIRMED`. Nếu webhook đến sau khi hold hết hạn, worker yêu cầu refund một lần và đơn chuyển `REFUND_PENDING` rồi `REFUNDED`. Không phát hành vé trong Phase 4. Xem [D24](docs/decisions/D24-phase4-sandbox-payment.md) và [audit Phase 4](docs/audits/phase-4.md) để biết trạng thái nghiệm thu. MassTransit v8/RabbitMQ vẫn theo D04; Phase 4 dùng transactional HTTP outbox, còn Phase 5 chuyển các business event sang broker với kiểm thử riêng.
## Phase 5: Ticket, QR và thông báo (đã nghiệm thu)

Booking cung cấp `GetPayableBooking` và `GetBookingSnapshot` qua gRPC V1 trong mạng nội bộ. Payment dùng snapshot để kiểm tra chủ đơn, giá và hạn giữ ghế trước khi tạo checkout; Ticket đối chiếu vé với Booking bằng worker có retry. CI Phase 5 đã xác nhận luồng này.

Booking xác nhận đơn sẽ phát `booking.confirmed` trong cùng giao dịch; Ticket tạo đúng một vé cho mỗi `booking_item_id` và phát `ticket.issued`. User dùng `GET /tickets/me`, `/tickets/{id}` và `/tickets/{id}/qr` với JWT còn phiên hiệu lực. QR SVG chứa token khó đoán, không chứa thông tin hành khách; database chỉ lưu hash. Notification ghi job một lần theo ticket, tra email từ User và gửi qua Mailpit nội bộ với retry. Một email bị lỗi không hủy đơn hay vé. [D25](docs/decisions/D25-ticket-issuance-and-notification.md) ghi quyết định; [audit Phase 5](docs/audits/phase-5.md) ghi bằng chứng nghiệm thu. Các business event `payment.*`, `booking.confirmed` và `ticket.issued` nay qua RabbitMQ/MassTransit v8; reference event cũ vẫn qua HTTP outbox. CI đã xác minh broker outage, consumer crash và replay.

## Phase 6: Fleet (đã nghiệm thu)

Fleet sở hữu xe, sơ đồ ghế và bảo trì trong `fleet_db`; xe/sơ đồ cũ ở Catalog chỉ đọc và được nhập giữ nguyên ID. Admin dùng `/admin/vehicles`, `/admin/seat-layouts` và lịch bảo trì qua Gateway. Trip dùng gRPC Fleet cho chuyến mới, giữ snapshot ghế của chuyến cũ. [CI run 47455555365](https://github.com/ngok0495-beep/CV/actions/runs/47455555365) đã pass; [audit Phase 6](docs/audits/phase-6.md) và [D26](docs/decisions/D26-fleet-ownership-and-migration.md) ghi bằng chứng.

## Phase 7: Driver and Employee (2026-12-05)

Driver and Employee now own separate PostgreSQL databases. Auth creates staff accounts and outbox events atomically; each service applies events with a transactional inbox and preserves the newest account status. Admin assigns an active Catalog operator explicitly. Driver eligibility checks an active account and a current driving license. Employee shifts require matching operator ownership and reject overlap. Staff profile and shift routes check role and live Auth session. See [D27](docs/decisions/D27-driver-employee-provisioning.md) and [Phase 7 audit](docs/audits/phase-7.md). Phase 7 passed [CI run 47480609511](https://github.com/ngok0495-beep/CV/actions/runs/47480609511).

## Phase 8: Dispatch (2026-12-05)

Dispatch owns a separate PostgreSQL database for assignments, resource reservations and history. Before assignment it calls private gRPC contracts from Trip, Fleet and Driver; Driver also checks Auth live status. Admin supplies an Idempotency-Key UUID. A single PostgreSQL transaction and exclusion constraints prevent overlapping active driver or vehicle reservations. The Driver assignment list is restricted to the authenticated driver and current operator. Compose limits each service connection pool to eight to support 20 concurrent assignment attempts within the local PostgreSQL connection budget. See [D28](docs/decisions/D28-dispatch-reservations.md) and [Phase 8 audit](docs/audits/phase-8.md). Phase 8 passed [CI run 47483373707](https://github.com/ngok0495-beep/CV/actions/runs/47483373707).

## Phase 9: Driver dashboard (accepted)

Drivers sign in through the Angular dashboard at `/`, view their current-operator assignments and trip details, accept or decline, read a minimal passenger manifest, report incidents, and move an accepted trip from boarding to departure and completion. Admin opens and closes boarding through Ticket for the Phase 9 prerequisite; Employee check-in is Phase 10 work. Trip requires the durable closed-boarding event before departure. Dispatch releases reservations after decline or completed-trip inbox delivery. See [D29](docs/decisions/D29-driver-trip-lifecycle.md) and [Phase 9 audit](docs/audits/phase-9.md). [CI run 47486505744](https://github.com/ngok0495-beep/CV/actions/runs/47486505744) accepted Phase 9.

## Phase 10: Employee dashboard (accepted)

Employees sign in through the same Angular page at `/` to view own-operator trips and shifts, clock in/out, sell held seats to a named User through the existing sandbox checkout, open/close boarding and check in issued tickets by QR. Counter bookings keep customer ownership and Employee creator audit fields. Cancellation requests enter `PENDING_REVIEW`; they do not automatically cancel or refund a booking. Shift reports show scoped sales and check-in activity. [CI run 47508603083](https://github.com/ngok0495-beep/CV/actions/runs/47508603083) accepted Phase 10. See [D30](docs/decisions/D30-employee-counter-and-checkin.md), [Phase 10 audit](docs/audits/phase-10.md) and the [Phase 0–10 work summary](docs/audits/phase-0-to-10-work-summary.md).

## Phase 11: Tracking simulation (accepted)

Tracking runs as a separate service with its own `tracking_db` on the existing PostgreSQL server. Trip publishes departure/completion through the durable outbox to RabbitMQ/MassTransit for Tracking and HTTP for existing consumers. A backend worker advances 60 fake GPS points at roughly three-second intervals, saves each checkpoint in PostgreSQL and broadcasts the committed point through SignalR. It does not request browser or driver device location. Only the assigned Driver can pause/resume; Admin can start/stop. Admin, ticket-owning User, assigned Driver and same-operator Employee can see their allowed trip. The Admin page displays Tracking access/action logs with actor role and time. A local Nginx-to-SignalR test measured five updates with a maximum 3,035 ms gap and 24 ms delivery lag. See [D31](docs/decisions/D31-tracking-simulation.md) and [Phase 11 audit](docs/audits/phase-11.md).

Quãng đường mặc định được ước tính từ tuyến giả cố định. Nếu có khóa `GOOGLE_MAPS_ROUTES_API_KEY` trong `.env.demo`, Tracking dùng [Google Routes Compute Routes](https://developers.google.com/maps/documentation/routes/compute_route_directions) một lần lúc tạo phiên để lấy quãng đường và polyline, không dùng dữ liệu kẹt xe. Google yêu cầu [API key và billing](https://developers.google.com/maps/documentation/routes/usage-and-billing); local demo hiện chưa có khóa nên chỉ đường dự phòng đã được kiểm thử. Để chạy trên volume demo cũ, tạo database logic Tracking bằng `scripts/phase11-tracking-db.sql` trước `docker compose --env-file .env.demo -f compose.demo.yml up -d --build`; volume mới tự khởi tạo database qua `deploy/postgres/init-databases.sh`. Mọi secret phải ở file `.env.demo` bị Git bỏ qua.

## Phase 12: Reporting (accepted)

Reporting is the fourteenth backend service. It owns `reporting_db` and projects Booking, Payment, Ticket and Employee events through RabbitMQ plus a private historical outbox feed. Admin can read revenue, trip statistics and Payment reconciliation or rebuild projections; Employee can read their own current-operator shift report; Driver can read current-operator statistics. The Employee UI uses the projected shift report. Reporting stores only normalized IDs, amounts, statuses and times. See [D32](docs/decisions/D32-reporting-projections.md) and [Phase 12 audit](docs/audits/phase-12.md). The full Phase 0–12 [CI run 48582459037](https://github.com/ngok0495-beep/CV/actions/runs/48582459037) passed.

For an existing demo volume, add a generated `REPORTING_DB_PASSWORD` to the ignored `.env.demo`, then run the guarded [database creation script](scripts/phase12-reporting-db.sql) in the PostgreSQL container with the password passed as psql variable `service_password`. A new volume creates the role and database automatically. Afterward run `docker compose --env-file .env.demo -f compose.demo.yml up -d --build`. The existing volume and all previous service databases remain intact.

## Phase 13: Audit and Admin dashboard (accepted)

Audit is the fifteenth backend service and owns `audit_db`. The Gateway assigns a correlation UUID, and authenticated requests are queued in each source's durable outbox for independent delivery to Audit. Admin can filter append-only events by time, actor, target, role, service and correlation. The Admin screen combines this log with Reporting revenue, trip statistics and Payment reconciliation. Trip statistics use a versioned Redis cache; PostgreSQL serves the same projection if Redis is unavailable. See [D33](docs/decisions/D33-audit-and-report-cache.md) and [Phase 13 audit](docs/audits/phase-13.md). The full Phase 0–13 [CI run 48696049033](https://github.com/ngok0495-beep/CV/actions/runs/48696049033) passed.

For an existing demo volume, add a generated `AUDIT_DB_PASSWORD` to the ignored `.env.demo`, then run [the Audit database creation script](scripts/phase13-audit-db.sql) in the PostgreSQL container with psql variable `service_password`. A fresh volume creates Audit automatically. Run `docker compose --env-file .env.demo -f compose.demo.yml up -d --build` afterward. The existing volume and service databases are preserved.

## Phase 14: Hardening and load verification (accepted for demo)

Nginx is the only published port (`127.0.0.1:8080`); internal APIs, gRPC, metrics and infrastructure console paths are blocked. Phase 14 checks role isolation, cross-origin refresh behavior, Auth rate limiting, common tracked-secret patterns, Booking gRPC deadline/outage, RabbitMQ poison/DLQ and corrected replay, and PostgreSQL backup/restore on synthetic data. The Gateway aggregate limit is 1,800 requests/minute after tuning. Local k6 measured 20 VU for 15 minutes: 17,960 requests at 19.91 requests/second, 0 errors, search p95 6.72 ms and seat-read p95 5.78 ms. A separate 20-seat hold burst and the 100-request same-seat race passed. See [D34](docs/decisions/D34-phase14-hardening.md), [Phase 14 audit](docs/audits/phase-14.md), the [backup runbook](docs/runbooks/backup-restore.md) and [CI run 48956364311](https://github.com/ngok0495-beep/CV/actions/runs/48956364311).

## Phase 15: V3 demo release

Start the local stack with `docker compose --env-file .env.demo -f compose.demo.yml up -d --build`, confirm the Demo Environment banner at `http://127.0.0.1:8080/`, then run `cloudflared tunnel --url http://127.0.0.1:8080`. Share only the current temporary HTTPS URL with authorized testers. Stop the tunnel with Ctrl+C before `docker compose --env-file .env.demo -f compose.demo.yml down`; omit `-v` to preserve demo volumes. The [demo release runbook](docs/runbooks/demo-release.md) covers test accounts, four-role checks, signed mock payment, simulated GPS, WebSocket reconnect, security limits, CI and private backup. The app uses only synthetic data and the mock provider; CI does not deploy to the host. See [D35](docs/decisions/D35-demo-release-boundary.md), the [Phase 15 audit](docs/audits/phase-15.md) and [CI run 48959665667](https://github.com/ngok0495-beep/CV/actions/runs/48959665667).

## Phase 16–18: diagnostics, Audit coverage and trace continuity

Private messaging diagnostics report outbox backlog, retries, consumer counters and RabbitMQ error-queue depth without exposing payloads. Audit covers failed anonymous logins and successful broker-worker commits. Booking now carries one correlation ID from its REST request through Trip gRPC, durable outbox and RabbitMQ to Reporting's worker Audit event; Auth uses the same ID for login-failure Audit. Existing event IDs still prevent duplicate inbox effects. [Phase 16](docs/audits/phase-16.md), [Phase 17](docs/audits/phase-17.md) and [Phase 18](docs/audits/phase-18.md) record the limits and evidence. [CI run 49768049260](https://github.com/ngok0495-beep/CV/actions/runs/49768049260) passed the Phase 1–18 regression and end-to-end trace check. This remains a synthetic local demo, not a production deployment.

## Phase 19: desktop booking web

The desktop Angular page brings search, featured routes, departure times, seat selection, passenger details and sign-in into one booking flow. Prices and Angular dates use the Vietnamese locale. The demo notice remains in the footer. Synthetic desktop browser checks cover city selectors, results, seat pricing, the login dialog and all four role dashboards. [Phase 19 audit](docs/audits/phase-19.md) and [CI run 49975881873](https://github.com/ngok0495-beep/CV/actions/runs/49975881873) record the evidence. This work does not deploy the application.

The Angular login survives F5 in the same browser tab by keeping only the access token and its original expiry in `sessionStorage`. On reload it checks `/auth/me` before restoring the dashboard. Logout or the one-hour deadline removes the stored token. See the [Phase 20 audit](docs/audits/phase-20.md).

## Phase 23: local RabbitMQ and Redis

The demo Compose stack runs RabbitMQ for service events and Redis for Admin trip-report caching. Both images were pulled and verified locally; the report cache populated after an authenticated synthetic request, and the payment-to-booking flow passed with RabbitMQ consumers active. See the [Phase 23 audit](docs/audits/phase-23.md). No production deployment was made.
