-- データソース Main (SQLite) の表: ログインするユーザーと一時ファイル。NetSuite のレコードはここに置かない
-- 初期ユーザー: admin / admin
-- netsuite_employee_id = NetSuite のアカウントでログインするときに突き合わせる従業員の internal ID (AppUser の LoginAccountContractField の ExternalLoginName)。
-- ichiro.sato はモックの従業員 1 (mock-data.json の employee)。パスワード (hash / salt) が空なので NetSuite のログイン専用
CREATE TABLE app_users (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    user_name TEXT NOT NULL UNIQUE,
    name TEXT,
    netsuite_employee_id TEXT,
    hash TEXT NOT NULL,
    salt TEXT NOT NULL,
    session_stamp TEXT
);

CREATE TABLE temporary_files (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    guid TEXT NOT NULL,
    created_date_time TEXT NULL
);

INSERT INTO app_users (id, user_name, name, hash, salt) VALUES
(1, 'admin', '管理者', 'pUNVPHEWYngAim7aUFjf6kWtIROxrpzJPprcipyPujw=', 'CPYn8K+ecURogSHP5KTZ04lEbiAjZoq9wvwk5aIAQQg=');

INSERT INTO app_users (id, user_name, name, netsuite_employee_id, hash, salt) VALUES
(2, 'ichiro.sato', '佐藤 一郎', '1', '', '');
