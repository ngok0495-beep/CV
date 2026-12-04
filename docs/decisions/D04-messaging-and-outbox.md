# D04: Messaging, Saga và transactional outbox/inbox

Trạng thái: Chấp nhận lựa chọn package cho Phase 0 ngày 2026-12-04. Phase 5 đã chuyển các luồng Payment → Booking → Ticket → Notification sang RabbitMQ/MassTransit v8 trong kiểm thử cục bộ; CI Phase 5 còn chờ xác minh.

## Quyết định

Giữ RabbitMQ và MassTransit cho kênh bất đồng bộ. Khóa `MassTransit.RabbitMQ` và `MassTransit.EntityFrameworkCore` ở **8.5.12** (kéo theo `MassTransit` 8.5.12), giấy phép **Apache-2.0** theo metadata `.nuspec` của đúng bản phát hành. Không dùng v9 hoặc package trả phí. Phase 5 chuyển riêng các event `payment.*`, `booking.confirmed`, `ticket.issued` qua RabbitMQ; HTTP outbox vẫn phục vụ các reference event khác. Hai publisher lọc theo event type nên không cùng phát một stream.

Saga, transactional outbox, inbox chống trùng và idempotency vẫn là hợp đồng bắt buộc. Bản ghi nghiệp vụ và outbox phải commit trong cùng transaction PostgreSQL; consumer phải commit inbox marker và hiệu ứng nghiệp vụ cùng nhau. Việc chọn package không đồng nghĩa các bảo đảm này đã được triển khai.

## Bằng chứng tương thích Phase 0

- `MassTransit`/`MassTransit.RabbitMQ`/`MassTransit.EntityFrameworkCore` 8.5.12 đều có nhóm dependency `net10.0` trong `.nuspec`; EF integration yêu cầu `Microsoft.EntityFrameworkCore.Relational >= 10.0.0`, RabbitMQ transport yêu cầu `RabbitMQ.Client >= 7.2.2`.
- Project `tests/Messaging.Compatibility.Tests` khóa MassTransit 8.5.12, Npgsql EF provider 10.0.4 và dùng EF Core 10.0.15. Restore/build .NET 10 đạt.
- Test trong container .NET 10 kết nối PostgreSQL 16 và RabbitMQ 4.1, khởi động bus, publish/consume một message thử trên queue riêng và biên dịch cấu hình EF bus outbox cho PostgreSQL; 1/1 test đạt. Test này không chạy publisher nghiệp vụ và không kiểm chứng fault recovery của outbox/inbox.
- `dotnet list ... package --vulnerable --include-transitive` không báo advisory cho project kiểm tra theo nguồn NuGet tại ngày kiểm tra. Bước quét lại trong [CI run 47299084957](https://github.com/ngok0495-beep/CV/actions/runs/47299084957) cũng đạt; cần quét lại trước khi triển khai thật.

## Giấy phép và giới hạn hỗ trợ

[Nhà phát hành xác nhận](https://massient.com/) v8 giữ giấy phép mở ban đầu nhưng hỗ trợ v8 kết thúc **31/12/2026**. [Tài liệu v9](https://masstransit.massient.com/configuration/license) yêu cầu license; v9 không được chọn. Rủi ro bảo trì sau hạn hỗ trợ phải được xem xét bằng ADR và quyết định của người dùng; không tự thay thế MassTransit bằng thư viện khác.

## Điều kiện triển khai tiếp

Trước khi đưa MassTransit vào một service nghiệp vụ: thiết kế migration outbox/inbox riêng, kiểm tra transaction và idempotency trên PostgreSQL/RabbitMQ thật, thử broker down/consumer crash/replay, và lập kế hoạch cutover tránh hai publisher. Nếu bản 8.5.12 không đáp ứng các test đó, báo cáo phương án để người dùng quyết định.

Phase 5 dùng các bảng PostgreSQL `outbox_events`/`inbox_events` hiện có làm transactional outbox/inbox và MassTransit 8.5.12 làm transport RabbitMQ cho ba luồng nghiệp vụ nêu trên. Bài thử cục bộ đã pass broker dừng/khởi động lại, Ticket bị kill/khởi động lại và replay năm event có ID khác nhau mà không nhân đôi vé. [D25](D25-ticket-issuance-and-notification.md) mô tả contract; [audit Phase 5](../audits/phase-5.md) sẽ chỉ đánh dấu nghiệm thu khi CI của các bài thử này thành công. EF integration vẫn được khóa trong compatibility test, chưa được dùng làm một publisher thứ hai.
