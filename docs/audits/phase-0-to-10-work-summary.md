# Ghi nhận công việc Phase 0–10

Tài liệu này là bản chốt lịch sử đến Phase 10. Phase 11 đã được tiếp tục; xem [audit Phase 11](phase-11.md) để biết trạng thái mới nhất.

Ngày lập: 2026-12-05. Tài liệu này tổng hợp những việc đã thực hiện trong các phiên làm việc trước và Phase 10. Trạng thái nghiệm thu dựa trên audit và CI của từng phase; chi tiết kiểm thử nằm trong các audit liên kết bên dưới.

| Phase | Công việc chính | Bằng chứng nghiệm thu |
| --- | --- | --- |
| [0](phase-0.md) | Nâng toàn bộ backend, Gateway và test lên .NET 10 LTS; chốt MassTransit 8.5.12 Apache-2.0; kiểm tra NuGet/npm, Compose, PostgreSQL, Redis, RabbitMQ, Gateway, REST/gRPC và CI. Giữ database, migration và volume. | [CI 47299084957](https://github.com/ngok0495-beep/CV/actions/runs/47299084957); các lần xác minh lại trong audit Phase 0. |
| [1](phase-1.md) | Auth/User: bốn role, seed Admin nội bộ, cấp tài khoản nhân sự, JWT và refresh rotation, email verification/reset, phân quyền hồ sơ và phục hồi outbox khi sự cố. | [CI 47331825930](https://github.com/ngok0495-beep/CV/actions/runs/47331825930). |
| [2](phase-2.md) | Catalog và Trip: nhà xe, bến, tuyến, snapshot xe/ghế, tạo và tìm chuyến, kiểm tra trùng lịch xe, migration giữ dữ liệu. | [CI 47336494725](https://github.com/ngok0495-beep/CV/actions/runs/47336494725). |
| [3](phase-3.md) | Booking và Trip hold ghế 10 phút, giá server, idempotency, chống tranh ghế, worker retry/expiry và phục hồi sau sự cố. | [CI 47376550577](https://github.com/ngok0495-beep/CV/actions/runs/47376550577). |
| [4](phase-4.md) | Sandbox Payment, webhook ký HMAC, Booking Saga, inbox, xác nhận giữ ghế và hoàn tiền bù trừ khi thanh toán muộn. | [CI 47381048059](https://github.com/ngok0495-beep/CV/actions/runs/47381048059). |
| [5](phase-5.md) | Ticket phát hành một vé mỗi booking item, QR chỉ lưu hash, Notification/Mailpit; business stream RabbitMQ/MassTransit v8, replay và khôi phục sự cố. | [CI 47451609153](https://github.com/ngok0495-beep/CV/actions/runs/47451609153). |
| [6](phase-6.md) | Fleet nhận quyền sở hữu xe, sơ đồ ghế, lịch bảo trì; nhập dữ liệu cũ với checkpoint; Trip lấy snapshot gRPC từ Fleet. | [CI 47455555365](https://github.com/ngok0495-beep/CV/actions/runs/47455555365). |
| [7](phase-7.md) | Driver/Employee tách database, nhận account event qua outbox/inbox, quyền theo nhà xe, bằng lái và ca trực không chồng lấn. | [CI 47480609511](https://github.com/ngok0495-beep/CV/actions/runs/47480609511). |
| [8](phase-8.md) | Dispatch sở hữu phân công và reservation, kiểm tra gRPC Trip/Fleet/Driver, idempotency, exclusion constraint chống chồng lịch, xử lý sự cố. | [CI 47483373707](https://github.com/ngok0495-beep/CV/actions/runs/47483373707). |
| [9](phase-9.md) | Driver dashboard, nhận/từ chối phân công, manifest tối thiểu, báo sự cố, trạng thái chuyến, boarding barrier và giải phóng reservation. | [CI 47486505744](https://github.com/ngok0495-beep/CV/actions/runs/47486505744). |
| [10](phase-10.md) | Employee dashboard, chấm công, bán vé tại quầy dùng hold/Payment/Ticket hiện có, mở/đóng boarding, QR check-in một lần, báo cáo ca và yêu cầu hủy chờ xem xét. | [CI 47508603083](https://github.com/ngok0495-beep/CV/actions/runs/47508603083), source `316ad73`; đã nghiệm thu. |

## Những quyết định và giới hạn đang áp dụng

- Kiến trúc vẫn theo kế hoạch 15 microservices và một API Gateway, bốn role Admin/User/Driver/Employee, .NET 10, gRPC, RabbitMQ/MassTransit v8, Saga/Outbox/Inbox, PostgreSQL và Redis. Không thay đổi kiến trúc hay thêm công nghệ trả phí.
- Secret nằm trong biến môi trường hoặc file `.env` bị Git bỏ qua. Các bản sao lưu Phase 7–10 được xác minh bằng `pg_restore -l` và nằm ở thư mục local bị Git bỏ qua; không xóa database hay Docker volume.
- Phase 10 chỉ ghi yêu cầu hủy `PENDING_REVIEW`; không tự thực hiện refund. Báo cáo ca là số liệu vận hành theo Employee, chưa thay thế Reporting projection của Phase 12.
- Các mục GPS Simulation, SignalR live tracking, Cloudflare Tunnel và kiểm thử tải 20 người đồng thời thuộc những phase tiếp theo, chưa được tuyên bố hoàn thành.
- Theo yêu cầu mới nhất của người dùng, **dừng sau Phase 10**. Không bắt đầu Phase 11 trong phiên này.
