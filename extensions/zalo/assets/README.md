# Logo và biểu tượng

**Hiện là bản TẠM**: `vni-logo.png` và `../icons/icon-*.png` chỉ là ba ô màu xanh dương, cam, xanh lá vẽ bằng script,
không phải logo thật của VNI.

Lấy logo thật từ https://vni.edu.vn (kế hoạch 16/12/2026, mục D) trên máy có mạng:

```sh
bash extensions/zalo/scripts/fetch-brand-assets.sh
```

Script chép `logovni.png` thành `vni-logo.png`, chép font mà trang dùng vào `../fonts/`, và nếu máy có ImageMagick (`magick`)
thì dựng lại biểu tượng 16, 32, 48, 128 px từ logo. Logo là tài sản của VNI, chỉ dùng trong tiện ích nội bộ của công ty.
