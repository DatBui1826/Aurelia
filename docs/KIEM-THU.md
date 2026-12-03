# Kiểm thử Aurelia Beta x64

1. Giải nén toàn bộ gói rồi mở `Aurelia/Aurelia.App.exe`. Runtime .NET 10 x64 nằm trong `Aurelia/dotnet-runtime`.
2. Bấm **Mở file trên máy** và chọn một FLAC 24 bit / 96 kHz. Nếu gói có thư mục `Mau-thu`, dùng `Aurelia-beta-24-96.flac` và giữ file `.lrc` cùng tên bên cạnh. Kiểm tra thông số nguồn, tạm dừng, tua và tiếp tục phát. Với lời đi kèm, bấm dòng **Mốc giữa bài** để tua tới 0:04, rồi chỉnh lời sớm 100 ms.
3. Đưa cùng file FLAC lên Drive của bạn. Đặt OAuth JSON loại Desktop app vào `%LOCALAPPDATA%\Aurelia\google-oauth-desktop.json`. Chọn file bằng **Thêm từ Google Drive**, phát từ thư viện và kiểm tra tiến độ, tua và gắn lời bằng **Chọn file lời (.lrc)**. Chỉnh lời sớm 100 ms cho bài Drive. [Thiết lập Google Cloud cho Aurelia](https://github.com/DatBui1826/Aurelia/blob/codex/drive-resilience/README.md#th%C3%AAm-v%C3%A0-nghe-flac-t%E1%BB%AB-google-drive)
4. Đóng và mở lại Aurelia. Phát lại bài từ thư viện Drive và kiểm tra độ lệch lời 100 ms. Trên máy thử, ngắt mạng rồi phát lại bản đã tải để kiểm tra thông báo phát ngoại tuyến. Bấm **Bộ nhớ đệm** để xem dung lượng.
5. Thêm hai FLAC ngắn từ cùng tài khoản, bật **Phát liên tiếp**, chọn bài đầu và bấm **Phát bài đã chọn**. Bài thứ hai phải bắt đầu sau khi bài đầu kết thúc. Thử tạm dừng bài đầu và kiểm tra hàng đợi đứng yên. Thử hủy lượt tải bài thứ hai và kiểm tra Aurelia giữ bài đầu. Sau khi nghe hết bài cuối, danh sách dừng.
6. Chọn một FLAC chưa tải rồi bấm **Giữ ngoại tuyến**. Kiểm tra bài tải xong và nút đổi thành **Bỏ giữ ngoại tuyến**. Đóng và mở lại, kiểm tra dung lượng đã giữ trong **Bộ nhớ đệm**, dọn bộ nhớ đệm nếu có bài tải tạm khác, rồi thử phát bản đã giữ khi mất mạng. Bấm **Bỏ giữ ngoại tuyến**, mở bài khác và dọn lại để kiểm tra bản tải cũ có thể được xóa.
7. Tìm một tên file tiếng Việt bằng từ khóa không dấu, rồi bật **Chỉ bài đã giữ ngoại tuyến**. Kiểm tra danh sách có thể trống, việc bỏ giữ loại bài khỏi bộ lọc và xóa từ khóa hiện lại các bài phù hợp. Thử phát liên tiếp từ danh sách đã lọc rồi đổi bộ lọc lúc bài đầu đang phát. Bài tiếp theo phải theo danh sách lúc bấm phát.
8. Chuẩn bị một FLAC có tên file khác với tiêu đề trong tag. Thêm vào thư viện, phát hoặc giữ ngoại tuyến rồi tìm riêng theo tiêu đề, nghệ sĩ, album và tên file. Mở lại ứng dụng và thử lại tìm kiếm với kết nối ngoại tuyến.
9. Chuẩn bị các FLAC cùng album có thứ tự tên file khác thứ tự đĩa và track. Giữ ngoại tuyến rồi chọn album trong **Tất cả album**. Kiểm tra thứ tự bài, kết hợp tìm kiếm hoặc bộ lọc ngoại tuyến, bật **Phát liên tiếp** và nghe chuyển bài theo danh sách. Chọn **Tất cả album** để xem lại cả bài thiếu tag album.

Ghi lại phiên bản Windows, thiết bị đầu ra, thông số nguồn, PCM giải mã và WASAPI Shared. Nếu có lỗi, ghi bước làm và thông báo hiện trong Aurelia.

Để kiểm tra DAC USB, chọn DAC làm đầu ra trong **Cài đặt Windows → Hệ thống → Âm thanh**, rồi bấm **Kiểm tra đầu ra** trong Aurelia. Sau khi mở bài, dòng **Thiết bị phát** cho biết đầu ra của luồng đang dùng. Nếu tai nghe cắm vào DAC bằng jack analog, hãy chọn tên tai nghe riêng trong **EQ tham số → Preset theo mẫu tai nghe**.

Để thử Exclusive, bật **Ưu tiên WASAPI Exclusive (thử nghiệm)** và mở mẫu `test-44100.flac` nếu gói có kèm. Ghi lại chế độ và định dạng luồng thực tế. Thử tua, tạm dừng rồi đổi sang mẫu `Aurelia-beta-24-96.flac`. Nếu Windows không cấp được luồng Exclusive, Aurelia hiển thị lý do và phát bằng Shared. Bỏ chọn tùy chọn để khôi phục Shared.

Để thử đổi đầu ra, phát một bài rồi chọn đầu ra khác trong phần Âm thanh của Windows hoặc rút DAC đang dùng. Aurelia báo đầu ra đã đổi, tạm dừng và giữ vị trí. Bấm **Phát** rồi đối chiếu tên thiết bị và đồng hồ phát. Lặp lại khi đang tạm dừng hoặc đã bật PEQ. Nếu có thể tạm ngắt tất cả đầu ra, thử bấm **Phát** khi chưa có thiết bị rồi kết nối lại và phát tiếp.

Để kiểm tra lời nhúng, mở một FLAC có tag `LYRICS` chứa mốc thời gian LRC và xem dòng **Lời đồng bộ · Nhúng trong FLAC**. Bấm một dòng để tua. Mở một FLAC có lời nhúng dạng văn bản để kiểm tra **Lời thường · Nhúng trong FLAC**. Quay lại bài đầu và chọn một file `.lrc` có nội dung khác để kiểm tra lời đã chọn được ưu tiên.
