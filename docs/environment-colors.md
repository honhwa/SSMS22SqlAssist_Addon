# Environment Colors

แถบสีและ badge ในหน้า query แต่ละหน้า บอกว่ากำลังอยู่บน DEV, UAT หรือ PRODUCTION

> **สถานะ:** ยังไม่ได้ทดสอบกับ SSMS จริง ผ่านเฉพาะ automated test, การแสดงหน้าจอนอก SSMS และการตรวจว่าชื่อสมาชิกภายในที่ใช้มีอยู่ใน `SQLEditors.dll` 22.200

## เปิดใช้งาน

เปิดอยู่เป็นค่าเริ่มต้น แต่ทุก Server จะขึ้น **UNKNOWN** จนกว่าจะตั้ง Rule เพราะ Rule ตัวอย่างปิดไว้ทั้งหมด

1. เปิด **Tools › SqlAssist › Options… › Environment Colors**
2. เลือก Rule ตัวอย่าง กด **แก้ไข** ให้ตรงกับชื่อ Server จริง แล้วกด **เปิด / ปิด** (หรือกด **เพิ่ม**)
3. ใส่ชื่อ Server / Database แล้วกด **Test**
4. กด **บันทึก** แถบสีเปลี่ยนทันที ไม่ต้องเปิด SSMS ใหม่

ฟีเจอร์นี้ไม่มีปุ่มลัด

## Rules

ตรวจจากบนลงล่าง ใช้ Rule แรกที่ตรง และต้องตรงทั้ง Server และ Database ไม่แยกตัวพิมพ์ใหญ่เล็ก

| ลำดับ | Server | Database | Environment |
|---|---|---|---|
| 1 | `SQL-PROD-01` | `*` | PROD |
| 2 | `*` | `*_PROD` | PROD |
| 3 | `SQL-UAT-*` | `*` | UAT |
| 4 | `*` | `*_UAT` | UAT |
| 5 | `SQL-DEV-*` | `*` | DEV |
| 6 | `*` | `*_DEV` | DEV |
| 7 | `localhost` | `*` | LOCAL |
| 8 | `.\SQLEXPRESS` | `*` | LOCAL |

- เทียบแบบ Wildcard (`*`, `?`), Exact, Contains, Starts With, Ends With หรือ Regular Expression (มี timeout)
- ฝั่ง Server เลือกเทียบกับชื่อ Server หรือเฉพาะชื่อ Instance ได้
- **UNKNOWN** = ไม่มี Rule ที่ตรง หรืออ่าน connection ไม่ได้ · **DISCONNECTED** = ไม่ได้เชื่อมต่อ
- ถ้า Rule ถัดไปให้ผลต่างจาก Rule ที่ใช้ แถบจะขึ้นคำเตือนว่าขัดแย้งกัน

## การแสดงผล

| ตั้งค่า | ตัวเลือก |
|---|---|
| ตำแหน่ง | บน, ล่าง, เส้นด้านซ้าย หรือผสมกัน |
| รูปแบบ | Color Bar + Badge, Color Bar + ชื่อ, Badge |
| ความหนา | 2–20 px |
| ข้อความ | Environment, Server, Database, สถานะ |

มีชื่อ Environment หรือข้อความกำกับเสมอ ไม่ใช้สีอย่างเดียว รองรับ Light, Dark และ High Contrast ถ้าไม่อยากเห็นแถบของ Environment ใด ให้แก้ไขแล้วเอาเครื่องหมาย "แสดงแถบสีในหน้า query" ออก

แถบอ่านจาก connection ของหน้านั้นโดยตรงเมื่อ SSMS แจ้งว่าเชื่อมต่อ เปลี่ยน database (รวมจาก dropdown และหลังรัน `USE`) หรือตัดการเชื่อมต่อ ไม่เปิด connection เพิ่ม ไม่รัน SQL และไม่เปลี่ยนสีเพียงเพราะมีคำว่า `USE` ในหน้า query

## Import / Export

**Export…** บันทึก Environments, Rules และการแสดงผลเป็น JSON **Import…** แทนที่ของเดิมหลังยืนยัน และมีผลเมื่อกดบันทึก ไฟล์ที่ผิดรูปแบบจะไม่ถูกนำเข้า

ไฟล์ export มีชื่อ Server และ Database ของคุณ ควรดูก่อนส่งให้คนอื่น ค่าที่ใช้อยู่เก็บใน `%APPDATA%\SqlAssist\settings.xml`

## ข้อจำกัด

- **ไม่ได้ป้องกันการรันบน Production** เป็นเพียงตัวบอก
- **เปลี่ยนสีแท็บ query ไม่ได้** (Highlight Query Tab) เพราะไม่พบ API ของ SSMS 22 ที่ปลอดภัย
- ถ้า connection หลุดขณะไม่ได้ใช้งาน SSMS ไม่แจ้ง แถบจะอัปเดตเมื่อกลับมาที่หน้านั้นหรือหลังรัน query
- อ่านจากส่วนภายในของ SSMS ถ้ารุ่นถัดไปเปลี่ยนไป แถบจะขึ้น UNKNOWN หรือไม่แสดง

## เมื่อมีปัญหา

- **Options ขึ้นว่าอ่านการตั้งค่าไม่ได้:** ข้อมูล Environment ใน `settings.xml` เสียหายหรือมาจากเวอร์ชันใหม่กว่า ของเดิมถูกเก็บไว้จนกว่าจะกด Import หรือ Restore Defaults
- **ขึ้น UNKNOWN:** ใช้ Test กับชื่อ Server ที่เห็นบนแถบ และดูว่า Rule เป็น Enabled
- **ได้ Environment ผิด:** เลื่อน Rule ที่เจาะจงกว่าขึ้นด้านบน
- **ไม่เห็นแถบ:** ดูว่าเปิดใช้งาน และ Environment นั้นไม่ได้ถูกซ่อน แล้วดู `%LOCALAPPDATA%\SqlAssist\SqlAssist.log`
