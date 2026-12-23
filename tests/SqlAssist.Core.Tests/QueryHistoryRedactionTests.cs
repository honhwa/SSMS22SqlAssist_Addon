using System.Linq;
using SqlAssist.Core.History;
using Xunit;

namespace SqlAssist.Core.Tests
{
    public class QueryHistoryRedactionTests
    {
        private const string Secret = "Hunter2";

        [Theory]
        [InlineData("CREATE LOGIN bob WITH PASSWORD = 'Hunter2', CHECK_POLICY = OFF")]
        [InlineData("ALTER LOGIN bob WITH PASSWORD=N'Hunter2' OLD_PASSWORD='Hunter2'")]
        [InlineData("ALTER LOGIN bob WITH PASSWORD 'Hunter2'")]
        [InlineData("CREATE LOGIN bob WITH PASSWORD = \"Hunter2\"")]
        [InlineData("CREATE USER bob WITH PASSWORD = 'a''Hunter2'")]
        [InlineData("CREATE DATABASE SCOPED CREDENTIAL c WITH IDENTITY = 'u', SECRET = 'Hunter2'")]
        [InlineData("OPEN MASTER KEY DECRYPTION BY PASSWORD = 'Hunter2'")]
        [InlineData("CREATE SYMMETRIC KEY k WITH KEY_SOURCE = 'Hunter2', ALGORITHM = AES_256 ENCRYPTION BY PASSWORD = 'Hunter2'")]
        [InlineData("DECLARE @password nvarchar(50) = 'Hunter2'")]
        [InlineData("DECLARE @x int, @pwd varchar(20); SET @pwd = 'Hunter2'")]
        [InlineData("SELECT @ApiKey = 'Hunter2'")]
        [InlineData("SELECT 'Hunter2' AS Password")]
        [InlineData("UPDATE Users SET Name = 'x', Password = 'Hunter2' WHERE Id = 1")]
        [InlineData("UPDATE Users SET Password = (SELECT 'Hunter2')")]
        [InlineData("UPDATE Users SET Password = CASE WHEN Id = 1 AND Name = 'x' THEN 'Hunter2' END")]
        [InlineData("UPDATE Users SET Password = UPPER(CONCAT('a', 'Hunter2'))")]
        [InlineData("SELECT 1 FROM Users WHERE Name='bob' AND (Password = 'Hunter2' OR 1=1)")]
        [InlineData("SELECT 1 FROM Users WHERE 'Hunter2' = Password")]
        [InlineData("SELECT 1 FROM Users WHERE LOWER([User Password]) LIKE '%Hunter2%'")]
        [InlineData("SELECT 1 FROM Users WHERE Password IN ('a', 'Hunter2')")]
        [InlineData("SELECT 1 FROM Users WHERE Password BETWEEN 'a' AND 'Hunter2'")]
        [InlineData("INSERT INTO Users(Name, Password) VALUES ('bob', 'Hunter2'), ('al', 'Hunter2')")]
        [InlineData("INSERT Users(Name, Pwd) SELECT 'bob', 'Hunter2'")]
        [InlineData("INSERT INTO AccessToken VALUES (1, 'Hunter2')")]
        [InlineData("EXEC dbo.AddUser @name = 'bob', @password = 'Hunter2'")]
        [InlineData("EXEC dbo.ResetPassword 'bob', 'Hunter2'")]
        [InlineData("BEGIN EXEC sp_addlogin 'bob', 'Hunter2' END")]
        [InlineData("sp_addlinkedsrvlogin 'srv', 'false', NULL, 'sa', 'Hunter2'")]
        [InlineData("SELECT PWDCOMPARE('Hunter2', password_hash) FROM sys.sql_logins")]
        [InlineData("SELECT ENCRYPTBYPASSPHRASE('Hunter2', Name) FROM T")]
        [InlineData("SELECT * FROM OPENROWSET('SQLNCLI', 'srv';'sa';'Hunter2', 'SELECT 1')")]
        [InlineData("SELECT * FROM OPENDATASOURCE('SQLNCLI', 'Server=x;UID=sa;PWD=Hunter2').db.dbo.t")]
        [InlineData("EXEC('ALTER LOGIN bob WITH PASSWORD = ''Hunter2''')")]
        [InlineData("DECLARE @cmd nvarchar(max) = N'Data Source=x;Password=Hunter2'")]
        [InlineData("SET @json = '{\"password\": \"Hunter2\"}'")]
        [InlineData("SET @url = 'https://bob:Hunter2@host/x'")]
        [InlineData("SET @h = 'Authorization: Bearer Hunter2'")]
        [InlineData("EXEC xp_cmdshell 'sqlcmd -S x -U sa -P Hunter2'")]
        [InlineData("SELECT 1 -- password: Hunter2")]
        [InlineData("/* the password is Hunter2 */ SELECT 1")]
        [InlineData(":connect srv -U sa -P Hunter2\nSELECT 1")]
        [InlineData("CREATE LOGIN bob WITH PASSWORD = 'Hunter2")]
        public void A_secret_never_stays(string sql)
        {
            var result = SensitiveDataRedactor.Redact(sql);
            Assert.True(result.FoundSecrets);
            Assert.DoesNotContain(Secret, result.Text ?? "");
            if (result.Text == null) return;
            Assert.False(SensitiveDataRedactor.Redact(result.Text).FoundSecrets, "Not stable: " + result.Text);
            Assert.True(SensitiveDataRedactor.Redact(sql, replace: false).MustSkip);
        }

        [Theory]
        [InlineData("SELECT Password FROM Users WHERE Name = 'bob' AND Id = 5")]
        [InlineData("SELECT TOP 10 * FROM dbo.พนักงาน WHERE ชื่อ = N'สมชาย' -- รายชื่อ")]
        [InlineData("CREATE TABLE T(Id int, Password nvarchar(50) NOT NULL)")]
        [InlineData("UPDATE Users SET Password = NULL WHERE Name = 'bob'")]
        [InlineData("INSERT INTO Orders(Id, Name) VALUES (1, 'x')")]
        [InlineData("SELECT 'unterminated")]
        [InlineData("PRINT 'Passed: 5'")]
        [InlineData("")]
        public void Ordinary_sql_is_saved_as_it_is(string sql)
        {
            var result = SensitiveDataRedactor.Redact(sql);
            Assert.False(result.FoundSecrets);
            Assert.Equal(sql, result.Text);
        }

        [Fact]
        public void Only_the_secret_is_replaced()
        {
            Assert.Equal("UPDATE U SET Name = 'x', Password = '***' WHERE Id = 7",
                SensitiveDataRedactor.Redact("UPDATE U SET Name = 'x', Password = 'Hunter2' WHERE Id = 7").Text);
            Assert.Equal("DECLARE @pin int = '***', @n int = 2", SensitiveDataRedactor.Redact("DECLARE @pin int = 1234, @n int = 2").Text);
        }

        [Fact]
        public void An_error_message_is_dropped_when_it_could_quote_a_secret()
        {
            Assert.DoesNotContain(Secret, SensitiveDataRedactor.RedactMessage("Conversion failed: 'Hunter2'", scriptHadSecrets: true));
            Assert.DoesNotContain(Secret, SensitiveDataRedactor.RedactMessage("Login with Password=Hunter2 failed", false));
            Assert.Equal("Invalid object name 'dbo.x'.", SensitiveDataRedactor.RedactMessage("Invalid object name 'dbo.x'.", false));
        }

        [Fact]
        public void The_hash_ignores_layout_but_not_values()
        {
            string hash = SensitiveDataRedactor.Hash("SELECT * FROM T WHERE a = 'x'");
            Assert.Equal(hash, SensitiveDataRedactor.Hash("select *\r\n  from t -- all\r\n where A='x'"));
            Assert.NotEqual(hash, SensitiveDataRedactor.Hash("SELECT * FROM T WHERE a = 'X'"));
        }

        [Fact]
        public void A_huge_script_is_checked_quickly()
        {
            string sql = string.Concat(Enumerable.Repeat("INSERT INTO T(Id, Name) VALUES (1, N'ข้อความ');\r\n", 100000)) + "SET @pwd = 'Hunter2'";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.DoesNotContain(Secret, SensitiveDataRedactor.Redact(sql).Text);
            Assert.True(clock.ElapsedMilliseconds < 10000, clock.ElapsedMilliseconds + " ms");
        }
    }
}
