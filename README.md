<div align="center" dir="rtl">

# WinGah — وین‌گاه

**ساعت زنده ایران (`UTC+3:30`)، تقویم هجری شمسی، اوقات شرعی آفلاین و یادآورهای هوشمند روی تسکبار ویندوز ۱۱**

*Lightweight, fast, glass-styled Windows 11 taskbar clock, Persian calendar & offline Iranian prayer times built with .NET 9 WPF + Win32.*

[![Latest Release](https://img.shields.io/github/v/release/MohammadHosseinLotfi/WinGah?style=for-the-badge&color=38BDF8&label=Release)](https://github.com/MohammadHosseinLotfi/WinGah/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/MohammadHosseinLotfi/WinGah/total?style=for-the-badge&color=34D399&label=Downloads)](https://github.com/MohammadHosseinLotfi/WinGah/releases)
[![Platform](https://img.shields.io/badge/Windows-11%20%7C%2010%20x64-0078D6?style=for-the-badge&logo=windows)](https://github.com/MohammadHosseinLotfi/WinGah/releases/latest)
[![.NET 9](https://img.shields.io/badge/.NET-9.0-512BD4?style=for-the-badge&logo=dotnet)](https://dotnet.microsoft.com/download/dotnet/9.0)
[![License](https://img.shields.io/github/license/MohammadHosseinLotfi/WinGah?style=for-the-badge&color=F59E0B)](LICENSE)

<br/>

### [دانلود آخرین نسخه (GitHub Releases)](https://github.com/MohammadHosseinLotfi/WinGah/releases/latest)

<br/>

<img src="docs/screenshots/hero-overview.png" alt="نمای اصلی وین‌گاه روی تسکبار ویندوز ۱۱ همراه با تقویم، اوقات شرعی و یادداشت‌ها" width="760" />

</div>

---

## پیش‌نمایش امکانات و تم‌های فصلی

<div align="center">

| تم بهار شکوفه‌ای (حالت روشن) | تبدیل تاریخ (تم پاییز طلایی) |
| :---: | :---: |
| <img src="docs/screenshots/spring-light.png" alt="تم فصلی بهار حالت روشن" width="360" /> | <img src="docs/screenshots/tools-converter.png" alt="مبدل سریع تاریخ شمسی، میلادی و قمری" width="360" /> |

| یادآورهای تهران و حالت مزاحم نشو | اوقات شرعی آفلاین و ۵۰ شهر ایران |
| :---: | :---: |
| <img src="docs/screenshots/notes-dnd.png" alt="یادآورهای به وقت تهران و حالت مزاحم نشو" width="360" /> | <img src="docs/screenshots/settings-prayer.png" alt="تنظیمات اوقات شرعی و انتخابگر شهرهای ایران" width="360" /> |

<br/>

**جستجوی سریع و آفلاین در مناسبت‌ها و یادداشت‌ها (`Ctrl + F`)**

<img src="docs/screenshots/search-offline.png" alt="کارت جانبی جستجوی سریع در مناسبت‌ها و یادداشت‌ها" width="740" />

</div>

---

## دانلود و نصب

از صفحه **[آخرین ریلیز (Releases)](https://github.com/MohammadHosseinLotfi/WinGah/releases/latest)** یکی از دو فایل زیر را دانلود و مستقیم اجرا کنید (بدون نیاز به نصب‌کننده):

| نسخه | حجم | مناسب برای |
| :--- | :---: | :--- |
| **`WinGah-*-Standalone-x64.exe`** | ~۶۰ MB | **پیشنهادی برای عموم:** کاملاً مستقل و بدون نیاز به نصب هیچ پیش‌نیازی؛ دانلود کنید و اجرا کنید. |
| **`WinGah-*-Portable-x64.exe`** | ~۸۲۰ KB | **فوق‌کم‌حجم:** اگر `.NET 9 Desktop Runtime` روی ویندوز شما نصب است. |

---

## ویژگی‌ها

- **نوار ساعت و تاریخ روی تسکبار ویندوز ۱۱:** نمایش دوخطی ساعت زنده تهران (با ثانیه قابل تنظیم) و تاریخ شمسی کنار ساعت ویندوز، هماهنگ با تم روشن/تیره تسکبار و مخفی‌شدن خودکار در بازی یا ویدیوی تمام‌صفحه.
- **آیکون پویا در System Tray:** نمایش عدد روز ماه به فارسی به‌همراه منوی راست‌کلیک شیشه‌ای برای کپی سریع تاریخ، حالت مزاحم نشو، تنظیمات و اجرای خودکار با ویندوز.
- **پاپ‌آپ شیشه‌ای با انیمیشن نرم:** نمای خلوت و مینیمال شامل ساعت زنده تهران، نشانگر روز/شب، اختلاف ساعت با سیستم، نوار شمارش معکوس وقت شرعی بعدی و تقویم ماهانه شمسی (با اسکرول ماوس و انتخاب سریع ماه/سال).
- **کارت کشویی جزئیات روز:** با کلیک روی هر روز، کارت جزئیات کنار تقویم باز می‌شود و شامل معادل‌های تاریخ با کپی یک‌کلیکی، جدول تاشوی اوقات شرعی، یادداشت‌ها و یادآورهای شخصی، و مناسبت‌ها و تعطیلات رسمی ایران (کاملاً آفلاین) است.
- **اوقات شرعی دقیق و ۱۰۰٪ آفلاین ایران:** محاسبه نجومی بدون نیاز به اینترنت یا API مطابق استاندارد رسمی **مؤسسه ژئوفیزیک دانشگاه تهران** (همراه با روش‌های لواء قم و جهانی)، پشتیبانی از ۵۰ شهر ایران (تمام ۳۱ مرکز استان + شهرهای بزرگ) و مختصات دلخواه، به‌همراه اعلان اختیاری اذان.
- **یادداشت و یادآور به وقت تهران (`UTC+3:30`):** ثبت سریع یادداشت یا یادآور با گزینه **تکرار سالانه** (مناسب تولد و سالگردها)، تب اختصاصی مدیریت یادآورها (`امروز` / `پیشِ رو` / `همه`) و اعلان شیشه‌ای با دکمه‌های «انجام شد» و «۱۰ دقیقه بعد (Snooze)».
- **جستجوی سریع و آفلاین (`Ctrl + F`):** کارت جانبی اختصاصی با فیلتر `همه` / `مناسبت‌ها` / `یادداشت‌ها`، نرمال‌سازی هوشمند حروف فارسی/عربی، ارقام و نیم‌فاصله و جستجوی ماه‌های شمسی و قمری.
- **حالت «مزاحم نشو» و ساعات سکوت (Do Not Disturb):** کنترل دستی و زمان‌دار (`۱ ساعت` / `تا ۰۸:۰۰ تهران`)، ساعات سکوت شبانه، هماهنگی خودکار با Focus و تمام‌صفحه ویندوز ۱۱ و ثبت بی‌صدای یادآورهای ازدست‌رفته بدون ازدست‌دادن هیچ یادآوری.
- **پالت‌های رنگی و تم‌های فصلی متحرک (۰٪ مصرف CPU در حالت بسته):** تم شیشه‌ای ویندوز ۱۱ (تیره/روشن) + تم‌های **بهار (شکوفه)**، **تابستان (نور آفتابی)**، **پاییز (برگ‌ریزان)**، **زمستان (برف ملایم)** و حالت **فصل خودکار**.
- **ابزارهای فشرده:** تبدیل تاریخ (شمسی ↔ میلادی ↔ قمری رسمی ایران)، محاسبه سن دقیق و تفاضل دو تاریخ.
- **به‌روزرسانی خودکار از GitHub Releases:** بررسی خودکار و دستی نسخه جدید، تشخیص هوشمند نسخه `Portable` / `Standalone` و جایگزینی و اجرای مجدد خودکار.
- **میانبر کیبورد سراسری امن:** پیش‌فرض `Ctrl + Alt + G`، قابل تغییر با تشخیص خودکار کلیدهای حساس ویندوز و تداخل‌ها.

---

## ارتباط و مجوز

- Telegram: [t.me/SirLotfi](https://t.me/SirLotfi)
- GitHub: [MohammadHosseinLotfi/WinGah](https://github.com/MohammadHosseinLotfi/WinGah)
- License: [MIT](LICENSE)
