# Kiểm thử Aurelia Beta x64

## Xác nhận bản chạy thử

Ghi mã SHA-256 của ZIP, `sourceCommit` và `sourceModified` trong `THONG-TIN-BAN-DUNG.json`. Dùng gói có `sourceModified` là `false` để kết quả gắn được với một commit cụ thể.

Để chốt beta, ưu tiên chạy bước 1–6 trên Windows 11 x64 sạch với tài khoản Drive thử. Dùng cùng một FLAC 24/96 ở hai nguồn, kiểm tra lời đồng bộ và thử mở lại khi mất mạng. Ghi rõ bước đạt, lỗi và bước chưa chạy. Sau khi sửa lỗi cản trở các luồng này, kiểm tra lại gói cuối trước khi phát hành.

## Các bước kiểm thử

1. Giải nén toàn bộ gói rồi mở `Aurelia/Aurelia.App.exe`. Runtime .NET 10 x64 nằm trong `Aurelia/dotnet-runtime`.
2. Bấm **Mở file trên máy** và chọn một FLAC 24 bit / 96 kHz. Nếu gói có thư mục `Mau-thu`, dùng `Aurelia-beta-24-96.flac` và giữ file `.lrc` cùng tên bên cạnh. Kiểm tra thông số nguồn, tạm dừng, tua và tiếp tục phát. Với lời đi kèm, bấm dòng **Mốc giữa bài** để tua tới 0:04, rồi chỉnh lời sớm 100 ms.
3. Đưa cùng file FLAC lên Drive của bạn. Đặt OAuth JSON loại Desktop app vào `%LOCALAPPDATA%\Aurelia\google-oauth-desktop.json`. Chọn file bằng **Thêm từ Google Drive**, phát từ thư viện và kiểm tra tiến độ, tua và gắn lời bằng **Chọn file lời (.lrc)**. Chỉnh lời sớm 100 ms cho bài Drive. [Thiết lập Google Cloud cho Aurelia](https://github.com/DatBui1826/Aurelia/blob/codex/drive-resilience/README.md#th%C3%AAm-v%C3%A0-nghe-flac-t%E1%BB%AB-google-drive)
4. Đóng và mở lại Aurelia. Phát lại bài từ thư viện Drive và kiểm tra độ lệch lời 100 ms. Trên máy thử, ngắt mạng rồi phát lại bản đã tải để kiểm tra thông báo phát ngoại tuyến. Bấm **Bộ nhớ đệm** để xem dung lượng.
5. Thêm hai FLAC ngắn từ cùng tài khoản, bật **Phát liên tiếp**, chọn bài đầu và bấm **Phát bài đã chọn**. Bài thứ hai phải bắt đầu sau khi bài đầu kết thúc. Thử tạm dừng bài đầu và kiểm tra hàng đợi đứng yên. Thử hủy lượt tải bài thứ hai và kiểm tra Aurelia giữ bài đầu. Sau khi nghe hết bài cuối, danh sách dừng.
6. Chọn một FLAC chưa tải rồi bấm **Giữ ngoại tuyến**. Kiểm tra bài tải xong và nút đổi thành **Bỏ giữ ngoại tuyến**. Đóng và mở lại, kiểm tra dung lượng đã giữ trong **Bộ nhớ đệm**, dọn bộ nhớ đệm nếu có bài tải tạm khác, rồi thử phát bản đã giữ khi mất mạng. Bấm **Bỏ giữ ngoại tuyến**, mở bài khác và dọn lại để kiểm tra bản tải cũ có thể được xóa.
7. Tìm một tên file tiếng Việt bằng từ khóa không dấu, rồi bật **Chỉ bài đã giữ ngoại tuyến**. Kiểm tra danh sách có thể trống, việc bỏ giữ loại bài khỏi bộ lọc và xóa từ khóa hiện lại các bài phù hợp. Thử phát liên tiếp từ danh sách đã lọc rồi đổi bộ lọc lúc bài đầu đang phát. Bài tiếp theo phải theo danh sách lúc bấm phát.
8. Chuẩn bị một FLAC có tên file khác với tiêu đề trong tag. Thêm vào thư viện, phát hoặc giữ ngoại tuyến rồi tìm riêng theo tiêu đề, nghệ sĩ, album và tên file. Mở lại ứng dụng và thử lại tìm kiếm với kết nối ngoại tuyến.
9. Chuẩn bị các FLAC cùng album có thứ tự tên file khác thứ tự đĩa và track. Giữ ngoại tuyến rồi chọn album trong **Tất cả album**. Kiểm tra thứ tự bài, kết hợp tìm kiếm hoặc bộ lọc ngoại tuyến, bật **Phát liên tiếp** và nghe chuyển bài theo danh sách. Chọn **Tất cả album** để xem lại cả bài thiếu tag album.
10. Chọn album đã nhận diện và thu hẹp danh sách bằng từ khóa. Bấm **Giữ album ngoại tuyến** và kiểm tra toàn bộ bài trong album được giữ. Lặp lại với bộ nhớ thử trống rồi hủy giữa lượt tải thứ hai. Bật **Chỉ bài đã giữ ngoại tuyến** để kiểm tra bài đầu còn đó, rồi thử lại sau khi mở ứng dụng.
11. Giữ bài trong hai album. Chọn một album, kiểm tra số bài đã giữ rồi thu hẹp danh sách bằng từ khóa. Bấm **Bỏ giữ album** và kiểm tra số bài đã giữ về 0, kể cả bài đang bị ẩn. Mở lại Aurelia và xác nhận album kia vẫn được giữ. Mở một bài đã bỏ giữ rồi dọn bộ nhớ đệm để kiểm tra bài đang mở tiếp tục phát.
12. Trong **Thêm từ Google Drive**, chọn thư mục có FLAC, file định dạng khác và một thư mục con. Ghi lại số FLAC trực tiếp mà Drive trả về với quyền hiện tại. Nếu thiếu bài, chọn file đó trực tiếp rồi thử chọn lại thư mục. Xác nhận thư viện không có bản trùng và chỉ tải nội dung khi phát hoặc giữ ngoại tuyến.
13. Chọn thư mục rồi mở lại Aurelia. Trên Drive, đổi tên một bài đã cấp quyền và chuyển thêm một FLAC đã cấp quyền vào thư mục. Bấm **Cập nhật thư mục**. Kiểm tra số bài mới và số bài đổi thông tin, sau đó bấm lại và xác nhận cả hai số về 0. Thử chuyển một bài ra ngoài thư mục và xác nhận mục đã nhập vẫn còn trong thư viện.
14. Lưu hai thư mục rồi mở **Quản lý thư mục** từ mũi tên cạnh **Cập nhật thư mục**. Cập nhật riêng một thư mục và xác nhận thư mục kia chưa được quét. Bỏ theo dõi một thư mục, mở lại ứng dụng rồi xác nhận thư mục đó đã rời danh sách cập nhật, còn bài đã nhập vẫn xuất hiện trong thư viện.
15. Chọn hai thư mục có các FLAC khác nhau và nhập thêm một FLAC riêng. Kiểm tra **Tất cả thư mục**, lọc riêng từng thư mục rồi kết hợp với ô tìm kiếm và bộ lọc ngoại tuyến. Mở lại ứng dụng và kiểm tra danh sách. Chuyển một bài đã cấp quyền giữa hai thư mục rồi cập nhật cả hai. Xác nhận bài đổi nhóm theo thư mục, còn tổng số bài trong thư viện giữ nguyên.
16. Chọn thư mục có ít nhất hai FLAC, rồi tìm một từ khóa chỉ khớp một bài. Bấm **Giữ thư mục ngoại tuyến** và kiểm tra số bài đã giữ trên tổng số bài trong thư mục. Xóa từ khóa, bật **Chỉ bài đã giữ ngoại tuyến** và xác nhận đủ bài, kể cả sau khi mở lại ứng dụng. Lặp lại với một thư mục khác và hủy trong lúc tải để kiểm tra các bài đã tải xong vẫn được giữ. Sau khi thêm một FLAC đã cấp quyền lên Drive và cập nhật thư mục, kiểm tra tổng số tăng rồi bấm giữ lại.
17. Giữ hai bài trong một thư mục và một bài nằm ngoài thư mục. Thu hẹp danh sách còn một bài, bấm **Bỏ giữ thư mục** và kiểm tra hộp xác nhận báo hai bài. Bấm **Hủy** và kiểm tra số bài đã giữ. Bấm lại rồi xác nhận để kiểm tra số bài đã giữ về 0, kể cả sau khi mở lại ứng dụng. Kiểm tra bài ngoài thư mục vẫn được giữ và các bản tải vừa bỏ giữ có thể được dọn trong **Bộ nhớ đệm**.
18. Mở menu cạnh **Cập nhật thư mục**, chọn **Tự cập nhật khi mở Aurelia…**, bật tùy chọn rồi lưu. Thêm một FLAC đã cấp quyền vào thư mục theo dõi và mở lại app. Bấm ngay **Mở file trên máy**, rồi đóng hộp chọn file. Kiểm tra bài mới hiện trong thư viện và chưa tải file. Thử mở lại khi mất mạng hoặc bấm **Hủy** trong lúc tự cập nhật. Kiểm tra danh sách đã lưu vẫn dùng được. Tắt tùy chọn rồi mở lại để xác nhận Aurelia không tự cập nhật. Nếu có hai tài khoản đã dùng, kiểm tra tùy chọn được lưu riêng cho từng tài khoản.
19. Mở **Quản lý thư mục** và xem thời điểm cập nhật thành công của hai thư mục. Cập nhật một thư mục dù danh sách bài giữ nguyên, rồi mở lại **Quản lý thư mục** để kiểm tra chỉ thời điểm của thư mục vừa cập nhật thay đổi. Đóng và mở lại app để xác nhận thời điểm được lưu. Nếu mất quyền với một thư mục, kiểm tra lượt cập nhật giữ thời điểm thành công trước đó.
20. Thử cập nhật thư mục đã theo dõi mà tài khoản thử vừa mất quyền đọc. Mở **Quản lý thư mục** và kiểm tra dòng **Không đọc được lúc** cạnh mốc thành công cũ. Mở lại app để kiểm tra cảnh báo và danh sách bài vẫn còn. Thử mất mạng với một thư mục còn quyền và kiểm tra không có dấu cảnh báo mới. Khôi phục quyền, cập nhật lại và kiểm tra cảnh báo biến mất.
21. Chuẩn bị hai thư mục có cảnh báo cùng một thư mục bình thường. Khôi phục quyền cho một thư mục, rồi bấm **Thử lại thư mục có cảnh báo (2)** trong **Quản lý thư mục**. Kiểm tra lượt thử chỉ xử lý hai thư mục từng có cảnh báo. Khi mở lại hộp thoại, chỉ thư mục chưa khôi phục quyền còn cảnh báo và nút báo **(1)**. Khôi phục quyền thư mục cuối, thử lại và xác nhận nút biến mất.
22. Trong **Quản lý thư mục**, kiểm tra nút **Mở trên Google Drive** chỉ khả dụng sau khi chọn một thư mục. Thử hai thư mục trùng tên và đối chiếu mã thư mục trên thanh địa chỉ với mục vừa chọn. Thử cả thư mục có cảnh báo, rồi trở về Aurelia và kiểm tra hộp quản lý vẫn mở, các nút thử lại và cập nhật đã chọn vẫn dùng được.
23. Trong **Quản lý thư mục**, chọn lần lượt hai thư mục có cùng tên và bấm **Sao chép liên kết**. Sau mỗi lượt, dán vào ô văn bản để đối chiếu địa chỉ chứa mã của đúng thư mục. Kiểm tra thông báo sao chép biến mất khi đổi mục và địa chỉ vừa sao chép vẫn dán được sau khi đóng Aurelia.
24. Tìm thư mục bằng tên tiếng Việt không dấu, rồi dùng một phần mã để tách hai thư mục trùng tên. Chọn một thư mục rồi đổi từ khóa sao cho mục đó biến mất. Kiểm tra các nút dành cho thư mục đã chọn tắt đi và thông báo hiện khi không có kết quả. Xóa từ khóa phải hiện lại danh sách đầy đủ với các nút dành cho mục đã chọn vẫn tắt cho đến khi chọn lại.
25. Khi có thư mục bình thường lẫn thư mục có cảnh báo, tìm và chọn một thư mục bình thường. Bật **Chỉ hiện cảnh báo** và kiểm tra mục đã chọn biến mất, các nút dành riêng cho mục đó tắt đi. Thử đổi từ khóa để tìm một thư mục có cảnh báo. Bỏ chọn **Chỉ hiện cảnh báo** và kiểm tra từ khóa vẫn được giữ. Số thư mục trên nút **Thử lại thư mục có cảnh báo** phải khớp với tổng số thư mục có cảnh báo trong thư viện.
26. Cập nhật khi có thư mục không đọc được. Bấm **Xem cảnh báo** trên thông báo và kiểm tra hộp quản lý mở với **Chỉ hiện cảnh báo** đã bật. Bỏ chọn để xem cả thư mục bình thường. Khôi phục quyền rồi cập nhật lại và kiểm tra thông báo thành công không có nút **Xem cảnh báo**.
27. Với hai thư mục có cảnh báo, tìm theo mã để chỉ hiện một thư mục. Kiểm tra **Thử lại cảnh báo đã lọc (1)** và **Thử lại thư mục có cảnh báo (2)**. Tìm từ khóa không khớp để kiểm tra nút thử theo bộ lọc biến mất. Tìm lại thư mục và bấm thử theo bộ lọc. Xác nhận lượt thử chỉ kiểm tra thư mục hiện trong kết quả.
28. Chọn thư mục có bài đã lưu trong bộ lọc thư viện, rồi cập nhật riêng thư mục khi Drive từ chối quyền đọc. Kiểm tra mục đang chọn hiện thêm **Không đọc được** và vẫn liệt kê các bài đã lưu. Mở lại Aurelia để xác nhận nhãn còn trong danh sách. Khôi phục quyền, cập nhật lại và kiểm tra nhãn biến mất.
29. Chọn một thư mục có cảnh báo trong bộ lọc thư viện và bấm **Xem cảnh báo** ngay dưới bộ lọc. Với hai thư mục trùng tên, kiểm tra hộp quản lý chọn đúng mã và **Cập nhật đã chọn** chỉ kiểm tra mục đó. Với cảnh báo của một tài khoản khác, kiểm tra Aurelia yêu cầu kết nối lại đúng tài khoản. Chọn thư mục bình thường và kiểm tra nút biến mất.
30. Trong **Quản lý thư mục**, kiểm tra **Xem bài trong thư viện** chỉ khả dụng sau khi chọn thư mục. Với hai thư mục trùng tên, có bài đã lưu khác nhau, thử nút với từng mã và kiểm tra bộ lọc thư viện chọn đúng thư mục. Thử cả thư mục có cảnh báo và thư mục chưa có bài. Nếu đã nhập từ khóa tìm bài trước khi mở quản lý, kiểm tra từ khóa vẫn còn khi quay lại thư viện.

Ghi lại phiên bản Windows, thiết bị đầu ra, thông số nguồn, PCM giải mã và WASAPI Shared. Nếu có lỗi, ghi bước làm và thông báo hiện trong Aurelia.

Để kiểm tra DAC USB, chọn DAC làm đầu ra trong **Cài đặt Windows → Hệ thống → Âm thanh**, rồi bấm **Kiểm tra đầu ra** trong Aurelia. Sau khi mở bài, dòng **Thiết bị phát** cho biết đầu ra của luồng đang dùng. Nếu tai nghe cắm vào DAC bằng jack analog, hãy chọn tên tai nghe riêng trong **EQ tham số → Preset theo mẫu tai nghe**.

Để thử Exclusive, bật **Ưu tiên WASAPI Exclusive (thử nghiệm)** và mở mẫu `test-44100.flac` nếu gói có kèm. Ghi lại chế độ và định dạng luồng thực tế. Thử tua, tạm dừng rồi đổi sang mẫu `Aurelia-beta-24-96.flac`. Nếu Windows không cấp được luồng Exclusive, Aurelia hiển thị lý do và phát bằng Shared. Bỏ chọn tùy chọn để khôi phục Shared.

Để thử đổi đầu ra, phát một bài rồi chọn đầu ra khác trong phần Âm thanh của Windows hoặc rút DAC đang dùng. Aurelia báo đầu ra đã đổi, tạm dừng và giữ vị trí. Bấm **Phát** rồi đối chiếu tên thiết bị và đồng hồ phát. Lặp lại khi đang tạm dừng hoặc đã bật PEQ. Nếu có thể tạm ngắt tất cả đầu ra, thử bấm **Phát** khi chưa có thiết bị rồi kết nối lại và phát tiếp.

Để kiểm tra lời nhúng, mở một FLAC có tag `LYRICS` chứa mốc thời gian LRC và xem dòng **Lời đồng bộ · Nhúng trong FLAC**. Bấm một dòng để tua. Mở một FLAC có lời nhúng dạng văn bản để kiểm tra **Lời thường · Nhúng trong FLAC**. Quay lại bài đầu và chọn một file `.lrc` có nội dung khác để kiểm tra lời đã chọn được ưu tiên.

## Kết quả khôi phục Drive thật

Chạy trên Windows 10 x64 build 19045 với FLAC 24 bit / 44,1 kHz đã được cấp quyền. Bộ thử dùng các lớp tải, cache và phát của Aurelia trong hồ sơ riêng. Sau lượt thử, cấu hình OAuth, kết nối đã lưu và thư viện chính có cùng SHA-256 như trước.

| Tình huống | Kết quả |
| --- | --- |
| Hủy giữa lượt tải thật sau khi đã có file `.part` | File tải dở được dọn và mục thư viện vẫn còn. Lượt tải lại khớp MD5 của Drive và phát được qua WASAPI Shared. |
| Mở tiến trình mới và chặn mạng riêng trong bộ thử | Bài đã giữ ngoại tuyến phát được qua WASAPI Shared. SHA-256 khớp bản tải đã hoàn thành. |
| Cho tiến trình truy cập mạng lại | Drive xác nhận metadata và Aurelia dùng lại bản đã tải. |
| Google Drive trả `404` cho mã thử không tồn tại | Aurelia chặn mục đó ở luồng ngoại tuyến. Mục bài có quyền vẫn dùng được. |
| Google OAuth trả `invalid_grant` cho mã làm mới cố ý sai | Aurelia xóa kết nối thử bị từ chối. Cache và thư viện thử vẫn còn. Sau khi nạp lại kết nối hợp lệ, Aurelia đọc được metadata và phát từ cache qua WASAPI Shared. |

### Kết nối lại và quyền tệp thử

- Trên Windows 10 x64, nút **Kết nối lại** mở Chrome. Sau khi xác nhận tài khoản đọc, Aurelia báo **Đã kết nối Google Drive** và lưu đúng phiên của tài khoản đó trong hồ sơ thử riêng.
- Trên Drive thật, tài khoản sở hữu đã tạo một tệp FLAC tổng hợp 24 bit / 96 kHz, chia sẻ riêng quyền **Người xem** cho tài khoản đọc, gỡ quyền rồi cấp lại. Danh sách chia sẻ của Drive xác nhận cả hai thay đổi.
- Trước khi chọn tệp qua **Thêm từ Google Drive**, API trả `404` khi Aurelia dùng phiên tài khoản đọc để kiểm tra tệp. Ca phát trước khi gỡ quyền, phát bị chặn sau khi gỡ và phát lại sau khi cấp quyền cần chạy sau khi đã chọn tệp trong Google Picker.

Ca phát xuyên suốt khi thay đổi quyền tệp trong Aurelia và kịch bản Windows 11 x64 đang tạm gác. Kết quả ở trên phản ánh những bước đã xác minh.
