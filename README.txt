СКИНЬ — локальный проект для JetBrains Rider

ASP.NET Core Web API, .NET 10, EF Core, PostgreSQL, Swagger, xUnit.
Лабораторные №1–5: общая лента текстов, ссылок и файлов, учётные записи
member/admin, вход и отзыв сессий, сроки хранения и фоновая очистка.
Пользовательский веб-интерфейс остаётся отдельным этапом. Для этих лабораторных
HTTP-операции показываются через Swagger и HTTP Client Rider.

Репозиторий: https://github.com/WingmanFPV2006/Skini (приватный).
В Rider откройте Skini.sln.

Быстрый запуск на этом компьютере
В терминале Rider из каталога проекта:
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Start-Local.ps1

Swagger: http://localhost:5080/swagger
Health:  http://localhost:5080/health
Профиль запуска Rider: Skini.Api из Properties/launchSettings.json.
После запуска локальной БД проект также запускается зелёной кнопкой Run.

Логин и пароль администратора находятся ТОЛЬКО в .local/demo-accounts.txt.
Они генерируются при локальной настройке и не коммитятся. Для проверки прав
на этом компьютере также создан пользователь student; его пароль там же.
В Swagger выполните POST /api/auth/login и вставьте поле token в Authorize.
Входящие запросы используют Authorization: Bearer <token>.

Тесты
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-Local.ps1
Или при уже работающем PostgreSQL:
  dotnet test Skini.sln
В Rider: окно Unit Tests, Run All Tests. Результат проверки: 29 успешно,
0 ошибок, 0 пропусков. Подробности — docs/verification-labs.txt.
Интеграционные тесты создают отдельную БД skini_tests_<GUID>, применяют ту же
schema.sql и после тестов удаляют только эту временную БД. Основная skini
и её записи не очищаются. Для CI можно задать SKINI_TEST_ADMIN_CONNECTION.

Архитектура
src/Skini.Common   DTO, enum'ы, общие контракты и DomainException.
src/Skini.Data     Сущности, EF Core mapping, репозитории и фабрики.
src/Skini.Core     Сервисы предметной области и проверки бизнес-правил.
src/Skini.Api      Прикладной HTTP-слой, контроллеры, авторизация и Swagger.
tests/Skini.Tests  Unit-тесты и интеграционные тесты HTTP + PostgreSQL.
Контроллер -> сервис Core -> репозитории Data -> контекст -> PostgreSQL.
На одну операцию фабрика создаёт отдельный набор репозиториев и контекст.

Файлы для защиты
docs/Пояснения_к_лабораторным.txt   Что говорить, какие файлы открыть, что показать.
docs/laboratory-stages.txt         Точное распределение по лабораторным.
docs/specification.html            Исходные требования и реляционная модель.
docs/implementation-status.txt     Граница учебной реализации и полного продукта.
erwin/Skini_final.erwin            Редактируемая схема erwin.
requests/skini.http               Готовые HTTP-запросы для Rider.

Для HTTP Client Rider выберите окружение local. На этом компьютере приватный
requests/http-client.private.env.json уже создан. На новом компьютере создайте
его вручную: {"local":{"login":"admin","password":"ваш локальный пароль"}}.
Этот файл игнорируется Git. После запроса Login HTTP Client запоминает token.

Локальная БД и настройки
Setup-Local.ps1 использует установленный PostgreSQL в D:\Program\PostgreSQL17\bin.
Если путь другой, передайте -PostgresBin "путь к bin" в Start-Local/Test-Local.
Создаётся отдельный кластер .local/postgres на 127.0.0.1:55432; установленная
служба PostgreSQL на 5432 и другие проекты остаются нетронутыми.
API подключается ограниченной ролью skini_app, владелец схемы skini_owner
не имеет LOGIN. Исходная SQL-схема — основной источник структуры: миграции EF
не используются для замены подготовленных CHECK и отложенных SQL-триггеров.

Для локальной демонстрации HTTP привязан к localhost. Для доступа с других
устройств потребуются отдельные настройки адреса, HTTPS и сети.
Пароли проверяет стандартный ASP.NET Core PasswordHasher (PBKDF2 с солью).
Сессии — случайные непрозрачные токены, в БД только SHA-256 от токена.
Это не JWT и не отдельный IdentityServer. Схема erwin из пяти таблиц сохранена.

История
lab-1  Требования и модель erwin.
lab-2  Сущности, enum'ы, слой данных и фабрики.
lab-3  Контроллеры, DTO, репозитории и бизнес-логика.
lab-4  Защита API, роли и отзыв сессий.
lab-5  Тесты, запуск и пояснения к защите.
Просмотр истории: Git > Log в Rider или git log --oneline --decorate.
Тег lab-3 показывает учебную версию с демонстрационным X-Demo-UserId;
в текущей версии этот заголовок не предоставляет доступ, нужен Bearer-токен.

Папки .local, bin/obj, настройки IDE и приватное HTTP-окружение исключены из Git.
В .local находятся БД, файлы загрузок, секреты и результаты тестирования.
Исходное описание пакета БД: docs/database-package.txt.
