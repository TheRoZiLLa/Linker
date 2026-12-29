# MouseBridge

ใช้ mouse และคีย์บอร์ดของ Windows 11 สองเครื่องร่วมกันผ่าน LAN โดยเลื่อน mouse ข้ามขอบจอไปอีกเครื่องได้จากทั้งสองฝั่ง

- **คีย์บอร์ดตาม mouse ของเครื่องตัวเอง** เช่น เมื่อ mouse ของ desktop อยู่บน notebook คีย์บอร์ดของ desktop จะพิมพ์ลง notebook ส่วน mouse และคีย์บอร์ดของ notebook ยังทำงานแยกตามปกติ
- **ภาษาและ Caps Lock เป็นของเครื่องที่รับตัวอักษร** แต่ละเครื่องจำสถานะของตัวเอง
- **Clipboard** ข้อความที่ copy ใช้ได้ทั้งสองเครื่อง
- **ลากไฟล์** จาก File Explorer หรือ desktop ข้ามขอบจอไปวางในโฟลเดอร์ของอีกเครื่อง
- **ควบคุมโปรแกรมที่รันแบบ Administrator ได้**

## ติดตั้ง

Build บนเครื่องที่มี [.NET 10 SDK](https://dotnet.microsoft.com/download):

```powershell
dotnet publish src -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
```

คัดลอก `dist\MouseBridge.exe` ไปทั้งสองเครื่อง ไม่ต้องติดตั้ง .NET เพิ่ม

## เริ่มใช้

1. เปิดแอปบน **desktop** เว้นช่อง "IP ของอีกเครื่อง" ให้ว่าง แล้วกด "บันทึกและเริ่ม" ถ้า Windows Firewall ถาม ให้อนุญาตเฉพาะ **Private networks**
2. เปิดแอปบน **notebook** กรอกรหัสจับคู่และ IP ที่เห็นบน desktop
3. เลือกว่า desktop อยู่ด้านไหนของ notebook แล้วกด "บันทึกและเริ่ม" อีกเครื่องจะตั้งด้านตรงข้ามให้เอง
4. เมื่อสถานะเป็น "เชื่อมต่อแล้ว" ให้เลื่อน mouse ชนขอบจอด้านนั้น

ปิดหน้าต่างแล้วแอปยังทำงานใน system tray ออกจากแอปได้จากเมนูคลิกขวาที่ไอคอน

ถ้าอีกเครื่องค้าง กด **Ctrl+Alt+F12** เพื่อดึง mouse และคีย์บอร์ดกลับมาทันที

## เชื่อมต่อไม่ได้

ถ้าขึ้นว่า "อีกเครื่องไม่ตอบ" ให้เปิด PowerShell แบบ Administrator บนเครื่องที่ **เว้นช่อง IP ว่าง** แล้วอนุญาตพอร์ตให้เฉพาะเครื่องใน LAN เดียวกัน:

```powershell
New-NetFirewallRule -DisplayName "MouseBridge" -Direction Inbound -Protocol TCP -LocalPort 47800 -RemoteAddress LocalSubnet -Action Allow
```

ถ้ายังไม่ได้ ให้ดูใน Windows Defender Firewall ว่ามีกฎ Block ของ MouseBridge หรือไม่ เพราะ Block มีผลเหนือ Allow

## ข้อจำกัด

- แต่ละเครื่องมี cursor เดียว ถ้าใช้ mouse สองตัวบนเครื่องเดียวกันพร้อมกัน ทั้งคู่จะขยับ cursor ตัวเดียวกัน
- Ctrl+Alt+Del, หน้าจอล็อก และหน้าต่างยืนยัน UAC ควบคุมข้ามเครื่องไม่ได้ เพราะ Windows กันไว้ ต้องใช้คีย์บอร์ดของเครื่องนั้น
- ไฟ Caps Lock บนคีย์บอร์ดแสดงสถานะของเครื่องที่คีย์บอร์ดเสียบอยู่ ไม่ใช่เครื่องที่กำลังพิมพ์
- ลากไฟล์ได้จากหน้าต่าง Explorer ที่อยู่หน้าสุดหรือ desktop เท่านั้น ถ้าปล่อยนอกหน้าต่างโฟลเดอร์ ไฟล์จะไปอยู่บน desktop
- ไฟล์จะถูกคัดลอก ไม่ใช่ย้าย และไม่เขียนทับไฟล์เดิม ชื่อซ้ำจะได้ `ชื่อ (2)`

## ความปลอดภัย

ข้อมูลทั้งหมดเข้ารหัสด้วย AES-256-GCM ใช้กุญแจใหม่ทุกครั้งที่เชื่อมต่อ (ECDH P-256) และยืนยันตัวตนด้วยรหัสจับคู่ ผู้ที่มีรหัสนี้และเข้าถึง LAN ได้จะควบคุมเครื่องได้ทั้งหมด **อย่าเผยแพร่รหัส และอย่าเปิดพอร์ต TCP 47800 ออกอินเทอร์เน็ต** รหัสเก็บใน `%APPDATA%\MouseBridge\config.json` โดยเข้ารหัสด้วย Windows DPAPI

แอปไม่ส่ง clipboard ที่โปรแกรมจัดการรหัสผ่านทำเครื่องหมายว่าห้ามติดตาม

## พัฒนา

```powershell
dotnet test
```

| ไฟล์ | หน้าที่ |
|---|---|
| `src/InputEngine.cs` | ดัก input ในเครื่อง และสร้าง input ที่รับมา |
| `src/PeerLink.cs` | เชื่อมต่อ ส่งข้อความ และเปิดการโอนไฟล์ |
| `src/SecureChannel.cs` | จับคู่และเข้ารหัส |
| `src/FileTransfer.cs` | ส่งและรับไฟล์ |
| `src/Explorer.cs` | อ่านไฟล์ที่เลือกและโฟลเดอร์ปลายทางจาก File Explorer |
