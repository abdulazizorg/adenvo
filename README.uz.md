<p align="center">
  <img src="src/Adenvo.Frame.App/Assets/adenvo-frame-mark.png" alt="Adenvo Frame logotipi" width="140">
</p>

<h1 align="center">Adenvo Frame</h1>

<p align="center">
  Internetsiz ishlaydigan, ochiq kodli kompyuter video muharriri.<br>
  Akkaunt ham, bulut ham kerak emas. Dastur hech qanday telemetriya yubormaydi.
</p>

<p align="center"><a href="README.md">English</a> · <b>O‘zbekcha</b></p>

![Adenvo Frame ish oynasi](docs/images/workspace.png)

> [!NOTE]
> Loyiha rivojlanishning dastlabki bosqichida. Loyiha fayli formati va interfeys hali o‘zgarishi mumkin, shuning uchun
> muhim ishlaringizning nusxasini saqlang. Har bir funksiyaning holati: [docs/STATUS.md](docs/STATUS.md) (inglizcha).

## Tez boshlash

64 bitli Windows kerak (Windows 11 da sinalgan). Repozitoriy papkasida PowerShell oching va quyidagini yozing:

```powershell
powershell -ExecutionPolicy Bypass -File .\setup.ps1 -Run
```

Skript .NET 10 SDK va FFmpeg borligini tekshiradi, yetishmaganini o‘rnatishdan oldin sizdan so‘raydi, keyin dasturni
yig‘adi, testlarni bajaradi va ishga tushiradi.

| Parametr | Vazifasi |
|---|---|
| `-CheckOnly` | Faqat nima yetishmasligini ko‘rsatadi |
| `-Yes` | So‘ramasdan o‘rnatadi va paket shartlarini qabul qiladi |
| `-SkipTests` | Testlarsiz yig‘adi |
| `-Publish` | `dist\AdenvoFrame-win-x64` ichida tayyor dastur yaratadi |
| `-Run` | Oxirida dasturni ochadi |

Qo‘lda o‘rnatish va xatolarni hal qilish: [docs/BUILDING.md](docs/BUILDING.md) (inglizcha).

## Imkoniyatlar

- **Montaj:** bir nechta video va audio yo‘lak, kesish, bo‘lish, guruhlash, tezlikni o‘zgartirish, kadrni muzlatish
- **Effektlar:** 21 ta effekt, 14 ta o‘tish, kalit kadrli animatsiya va tayyor animatsiyalar
- **Rang:** rang tuzatish, egri chiziqlar, rang g‘ildiraklari, HSL va o‘lchov grafiklari
- **Maskalar:** to‘rtburchak, ellips va qo‘lda chiziladigan maskalar
- **Matn va ovoz:** sarlavha shablonlari, shakl chizish va 42 ta original tovush effekti
- **Loyihalar:** avtomatik saqlash, tiklash va media bilan birga bitta `.adenvo` paketga yig‘ish
- **Eksport:** MP4 (H.264/AAC) va WAV. Har bir tayyor fayl qayta ochib tekshiriladi

**Hali yo‘q:** subtitrlar, ekvalayzer, LUT, obyektni kuzatish, GPU tezlatish, AI yordamida montaj, o‘rnatuvchi dastur,
macOS va Linux versiyalari.

## Birinchi montaj

1. **New project** tugmasini bosing va formatni tanlang.
2. <kbd>Ctrl</kbd>+<kbd>I</kbd> bilan media qo‘shing va uni vaqt chizig‘iga torting.
3. <kbd>S</kbd> klipni bo‘ladi, <kbd>Delete</kbd> o‘chiradi, <kbd>Space</kbd> ijro etadi.
4. Chap paneldan effekt, o‘tish yoki sarlavhani klipga torting.
5. <kbd>Ctrl</kbd>+<kbd>E</kbd> bilan eksport qiling. <kbd>F1</kbd> barcha buyruqlarni qidiradi.

## Maxfiylik va litsenziya

Dastur kodi internetga so‘rov yubormaydi va API kalit talab qilmaydi. Fayllaringiz kompyuteringizda qoladi.
Loyiha [Apache License 2.0](LICENSE) asosida tarqatiladi. FFmpeg alohida dastur bo‘lib, o‘z litsenziyasiga ega.
