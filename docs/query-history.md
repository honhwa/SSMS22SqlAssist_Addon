# Query History

เก็บ SQL ที่รันใน SSMS 22 ไว้ในเครื่อง เพื่อค้นหา เปิดดู คัดลอก และนำกลับมาใช้ แม้ปิด SSMS แล้วเปิดใหม่

> **สถานะ:** ยังไม่ได้ทดสอบกับ SSMS จริง ผ่านเฉพาะ automated test, การแสดงหน้าจอนอก SSMS และการตรวจว่าชื่อสมาชิกภายในที่ใช้มีอยู่ใน `SQLEditors.dll` 22.200

## เปิดใช้งาน

ปิดอยู่เป็นค่าเริ่มต้น จะไม่บันทึกอะไรจนกว่าจะเปิดเอง

1. เปิด **Tools › SqlAssist › Query History** หรือกด **Ctrl+Alt+H**
2. กด **เปิดใช้งาน** ในแถบด้านบน แล้วยืนยัน (หรือเปิดที่ Options › Query History)

Ctrl+Alt+H เป็นปุ่มของ `Debug.Threads` ใน Visual Studio แต่ profile ของ SSMS 22 ไม่ได้ใช้ปุ่มนี้ ถ้าตั้งไว้เองให้เปลี่ยนที่ Tools › Options › Environment › Keyboard

## สิ่งที่บันทึก

- บันทึกทุกครั้งที่ SSMS เริ่มรัน ไม่ว่าจากปุ่ม เมนู หรือคีย์ลัด ถ้าเลือกข้อความไว้จะเก็บเฉพาะส่วนที่เลือก
- รัน SQL เดิมซ้ำเป็นคนละรายการ
- ไม่บันทึก: Parse, Estimated Plan, คำสั่งที่ถูกยกเลิกในคำเตือนก่อน Execute และ SQL ที่ SqlAssist ใช้โหลดข้อมูลเอง
- แต่ละรายการมีเวลาเริ่ม/จบ, Duration, Server, Database, Environment ณ เวลารัน, ชื่อเอกสาร, สถานะ, ข้อความ error, จำนวนแถว, Favorite, Note และ Tags

| สถานะ | ความหมาย |
|---|---|
| OK | SSMS แจ้งว่าสำเร็จ และไม่พบ error ระหว่างรัน |
| Error | มี error อย่างน้อยหนึ่งรายการ |
| Cancelled | ผู้ใช้ยกเลิก |
| Running | กำลังรัน |
| Unknown | ยืนยันผลไม่ได้ เช่น ปิด SSMS ระหว่างรัน |

**Rows** เป็นยอดรวมที่ SSMS แจ้ง ไม่แยกว่าเป็นแถวที่แก้ไขหรือแถวที่คืนมา

## ใช้งาน

| ทำอะไร | วิธี |
|---|---|
| ค้นหา | พิมพ์ในช่องค้นหา ต้องพบทุกคำใน SQL, Server, Database, ชื่อเอกสาร, Note หรือ Tags |
| กรอง | Server, Database, Env, Status, Duration, Date, Favorites Only |
| เรียง | คลิกหัวคอลัมน์ Time หรือ Duration |
| รวม SQL ที่เหมือนกัน | ติ๊ก Group Similar คอลัมน์ Runs บอกจำนวนครั้ง |
| เปิดในหน้า query ใหม่ | ดับเบิลคลิก, Enter หรือ Open New Query |
| แทรกที่ cursor | Insert |
| คัดลอก / ลบ | Ctrl+C / Delete |
| ส่งออก | เลือกรายการแล้วกด Export (.sql, .json, .csv) |

การเปิดหรือแทรก SQL **ไม่รันให้และไม่สลับ connection** ถ้า connection ปัจจุบันต่างจากต้นทาง หรือเป็นการข้ามระหว่าง Production กับ Environment อื่น จะเตือนก่อน

## ตั้งค่า (Options › Query History)

| ค่า | เริ่มต้น |
|---|---|
| จำนวนรายการสูงสุด | 10,000 |
| เก็บไว้กี่วัน | 90 |
| ขนาด SQL สูงสุดต่อรายการ | 1,024 KB (เกินนี้เก็บเฉพาะส่วนต้น) |
| บันทึก query ที่ล้มเหลว / ที่ถูกยกเลิก | เปิด |
| ไม่บันทึกบน Production | ปิด |
| ไม่บันทึกจาก Server / Database ที่ระบุ | ว่าง (ใช้ `*` และ `?` ได้) |
| ไม่ลบรายการโปรดตอนล้างอัตโนมัติ | เปิด |
| ปกปิดข้อมูลลับ | เปิด |

"ไม่บันทึกบน Production" ดูจาก Environment ที่ติ๊กเป็น Production ใน [Environment Colors](environment-colors.md) จึง**ต้องมี Rule ที่ระบุ Production ได้ก่อน** Server ที่ไม่ตรง Rule ใดเลยจะเป็น UNKNOWN และยังถูกบันทึก

การยกเว้น Database และ Production ดูทั้ง database ของ connection และชื่อที่อยู่ใน script (`USE HR`, `HR.dbo.Salary`) รวมถึง linked server (`SRV.HR.dbo.Salary`, `OPENQUERY`, `EXEC (...) AT`) ถ้าตรวจไม่ได้จะถือว่าถูกยกเว้น แต่มองไม่เห็นชื่อใน dynamic SQL, synonym หรือภายใน stored procedure

## ที่เก็บและความเป็นส่วนตัว

- ไฟล์ `%LOCALAPPDATA%\SqlAssist\query-history.db` (SQLite) อาจมี `-wal` และ `-shm` อยู่ข้างกันขณะใช้งาน
- **ไฟล์ไม่ได้เข้ารหัส** ใครที่เข้าบัญชี Windows นี้ได้ก็อ่านได้
- ไม่ส่งออกนอกเครื่อง ไม่ส่งให้ AI Assistant และไม่เก็บ connection string, token หรือรหัสผ่านของ connection
- ค่าลับที่ตรวจพบใน SQL ถูกแทนด้วย `'***'` ก่อนเขียนไฟล์ ถ้าไม่แน่ใจว่าปกปิดได้ครบจะไม่บันทึก script นั้น ถ้าปิดการปกปิด script ที่มีข้อมูลลับจะไม่ถูกบันทึกเลย
- **ตรวจไม่พบ** ค่าลับที่ไม่มีชื่อกำกับ เช่น `INSERT INTO Users VALUES ('bob', 'รหัส')` หรือ `EXEC dbo.CreateUser 'bob', 'รหัส'` และข้อความ error จาก server อาจมีข้อมูลในตารางติดมา

### ล้างประวัติ

- ทั้งหมด: **Clear History** ในหน้าต่าง หรือใน Options (รวมรายการโปรด เรียกคืนไม่ได้)
- บางรายการ: เลือกแล้วกด Delete
- ปิด SSMS ทุกหน้าต่างแล้วลบไฟล์ `query-history.db*` ก็ได้

## ข้อจำกัด

- อ่านเหตุการณ์จากส่วนภายในของ SSMS ที่ไม่มี API สาธารณะ SSMS รุ่นถัดไปอาจทำให้บันทึกไม่ได้ (การรัน query ไม่ได้รับผลกระทบ และจะมีบันทึกใน log)
- Results to Text อ่านข้อความ error ไม่ได้ แต่สถานะยังถูกต้อง
- ช่อง Database เป็น database ตอนเริ่มรัน ถ้าใน script มี `USE` รายการจะยังแสดง database เริ่มต้น
- SQLCMD mode ที่ใช้ `:connect` จะแสดง connection ของหน้าต่าง ไม่ใช่ของ `:connect`
- connection แบบ Entra ID: Open New Query จะเปิดหน้าที่ยังไม่ได้เชื่อมต่อ
- Preview แสดง 60,000 ตัวอักษรแรก ส่วน Copy และ Open ใช้ข้อความเต็มที่เก็บไว้
- ใช้ `winsqlite3.dll` ที่มากับ Windows 10 / Server 2016 ขึ้นไป

## เมื่อมีปัญหา

- **ไม่มีรายการใหม่:** ดูว่าเปิดใช้งานแล้ว, Date ไม่ได้กรองออก และ Server / Database / Production ไม่ได้ถูกยกเว้น
- **script หนึ่งไม่ถูกบันทึก:** อาจมีข้อมูลลับที่ปกปิดได้ไม่แน่นอน
- **ไฟล์เสียหาย:** จะถูกย้ายเป็น `query-history.db.damaged-<เวลา>` แล้วเริ่มไฟล์ใหม่
- error อยู่ใน `%LOCALAPPDATA%\SqlAssist\SqlAssist.log` ซึ่งไม่มีข้อความ SQL
