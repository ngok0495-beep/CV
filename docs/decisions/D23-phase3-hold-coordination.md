# D23: Điều phối giữ ghế trong Phase 3

Trạng thái: chấp nhận cho Phase 3 sau [CI run 47376550577](https://github.com/ngok0495-beep/CV/actions/runs/47376550577). Không thay đổi D04.

Booking ghi booking `PENDING_HOLD`, saga state, request payload và idempotency key trong cùng PostgreSQL transaction. Sau commit, Booking gọi gRPC `HoldSeats` với operation ID đã lưu. Trip sở hữu ghế và khóa các hàng `trip_seats` trong một transaction; cả nhóm ghế được giữ hoặc toàn bộ giao dịch rollback. Trip lưu `seat_holds.operation_id` unique và request hash để lời gọi lặp trả cùng hold, lời gọi cùng ID khác nội dung bị từ chối. Booking ghi items, tổng tiền, `AWAITING_PAYMENT` và outbox trong cùng transaction chỉ sau khi nhận hold hợp lệ.

Worker Booking thử lại `PENDING_HOLD` bằng cùng operation ID sau timeout/restart; worker Trip nhả hold hết hạn và Booking đối soát trạng thái. `ReleaseHold` và `CommitHold` idempotent theo hold/booking; `CommitHold` chỉ cho hold active, chưa hết hạn. Phase 3 không gọi `CommitHold` từ luồng thanh toán và không cấp vé. Giới hạn đồng thời 16 lệnh tạo Booking trên một instance bảo vệ pool PostgreSQL khi 100 request tranh ghế; quyền giữ ghế vẫn do row lock và trạng thái Trip quyết định.

Mục 19.3 cho phép gRPC adapter đồng bộ gọi cùng handler với operation ID cho use case cần phản hồi ngay. Phase 3 chỉ có một đường lệnh giữ ghế qua gRPC; không gửi thêm command RabbitMQ cho cùng bước. D04 vẫn giữ MassTransit v8/RabbitMQ cho kênh bất đồng bộ và outbox/inbox; HTTP outbox hiện có tiếp tục hoạt động đến khi cutover có migration và fault test riêng. Các bước Payment, Ticket và Saga đầy đủ thuộc các phase sau, không được coi là đã hoàn tất trong Phase 3.
