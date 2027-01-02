-- PostgreSQL database dump
-- The dump header claims PostgreSQL, but IDENTITY(1,1) and nvarchar are syntax
-- PostgreSQL rejects. The statement stays engine-unknown with a recorded conflict.
CREATE TABLE dbo.orders (Id int IDENTITY(1,1), Name nvarchar(80));
