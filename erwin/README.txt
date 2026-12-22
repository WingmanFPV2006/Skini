СКИНЬ — реляционная модель в CA ERwin Data Modeler
Дата: 12 декабря 2026 года.

Основной файл: Skini_final.erwin
Это настоящий бинарный файл модели, сохранённый через установленный erwin 7.3,
а не изображение с переименованным расширением.
Снимок открытой диаграммы: erwin-preview.png.
Проверка сохранённого файла: verification.json.

Открытие
1. Запустите CA ERwin Data Modeler.
2. File > Open > Skini_final.erwin.
3. Если появляется ODBC Connection, нажмите Close: для просмотра модели
   подключение к PostgreSQL не требуется.
4. В списке Logical / Physical выберите нужное представление.
   Для всей диаграммы: View > Zoom > Fit Model.
   Типы: Format > Table Display > Column Datatype в Physical.
5. Сохранение изменений: File > Save.

Состав
5 таблиц, 36 полей, 5 первичных ключей, 3 уникальных ключа и 5 внешних связей.

app_user       — пользователь домашней общей ленты;
auth_session   — сессия входа на устройстве;
entry          — текст, ссылка или файловая запись;
attachment     — метаданные файла на диске;
audit_event    — диагностическое событие.

Связи
auth_session.user_id -> app_user.user_id, обязательная, 0..N сессий.
entry.owner_id -> app_user.user_id, обязательная, 0..N записей.
entry.deleted_by -> app_user.user_id, необязательная, 0..N удалений.
attachment.entry_id -> entry.entry_id, идентифицирующая, 0..1 вложение.
audit_event.actor_id -> app_user.user_id, необязательная, 0..N событий.

attachment.entry_id одновременно PK и FK; при удалении entry метаданные файла
удаляются каскадно. Для остальных связей задан ON DELETE RESTRICT.
Уникальны app_user.login, auth_session.token_hash и attachment.storage_key.
audit_event.subject_entry_id — историческая ссылка, намеренно без FK.

Правило «у file ровно одно attachment, у text/link ни одного» и прочие CHECK
описаны в определениях сущностей и исходной database/schema.sql.
Условную обязательность вложения обеспечивают SQL-триггеры, а не только линия
0..1 на ER-диаграмме. Файлы хранятся на диске, их содержимого в модели БД нет.

Совместимость
Установлен CA ERwin Data Modeler 7.3.0.1666. Модель Logical/Physical использует
профиль ODBC/Generic 2.0. Имена таблиц и полей, BIGINT, TIMESTAMPTZ, UUID,
BYTEA, JSONB и остальные строки типов сохранены из PostgreSQL-схемы.
Для развёртывания PostgreSQL используйте database/schema.sql: Generic DDL
из старого erwin не заменяет исходный скрипт с IDENTITY, CHECK и PL/pgSQL.
В PostgreSQL-схему изменения при создании модели не вносились.

Проверка
После сохранения модель повторно открыта через API erwin; выполнены
179 проверок структуры, типов, NULL, PK/AK/FK, кардинальности и ON DELETE.
Кроме этого, модель открыта и просмотрена в графическом интерфейсе erwin.

Вспомогательные скрипты
build-model.ps1           Создать структуру из database/schema.sql.
layout-model.ps1          Расположить таблицы и задать стороны соединений.
repair-identifying-key.ps1 Проверить привязку составной роли PK/FK вложения.
verify-model.ps1          Сверить сохранённую модель со schema-map.json.
open-model.ps1            Открыть модель через установленный erwin.

Для API erwin 7.3 нужен 32-битный Windows PowerShell; перед перестроением
закройте модель в erwin. Например, из каталога erwin:
  C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\verify-model.ps1

schema-map.json — структурный снимок database/schema.sql на момент создания.
Повторная генерация перезаписывает модель и её оформление; для обычного
редактирования открывайте сам Skini_final.erwin.
