# DayCarry 보안 적용 기록

2026년 12월 16일 · Windows x64 앱과 Notion 연결 서버

## 적용 범위

앱과 서버를 .NET 10 LTS로 옮기고 백업을 보호했다. 12월 16일에 Drive API 연결을 선택 폴더에 암호화 백업 사본을 저장하는 방식으로 변경했다.

| 대상 | 동작과 한계 | 코드 |
| --- | --- | --- |
| PC 기록 | 새 임시 파일은 현재 Windows 사용자와 SYSTEM만 접근하도록 만들고 쓰기 완료 후 교체한다. 실패 시 원본을 유지한다. 이전 파일과 상위 폴더의 권한은 일괄 수정하지 않는다. | [PrivateFiles](Planner/PrivateFiles.cs), [PlannerStore](Planner/PlannerData.cs), [SecretStore](Planner/CloudContracts.cs) |
| 백업 사본 | 선택한 폴더에 AES-GCM 암호화 백업만 저장한다. 사본을 만들기 전 복호화와 형식을 검사하고, 완전히 기록한 뒤 파일 이름을 확정한다. 동일 이름의 다른 파일은 보존한다. 사본의 접근 권한은 선택한 폴더를 따른다. | [BackupArchive](Planner/BackupArchive.cs) |
| 기존 설정 | 이전 Drive API 연결 및 기존 전송 대기는 중지한다. 폴더나 암호를 바꾸면 이전 사본 대기를 취소하고 PC 백업을 보존한다. 연결이 끊긴 폴더에는 재시도한다. | [SyncService](Planner/SyncService.cs), [백업 설정](Planner/SyncBackupPage.cs) |
| 외부 기록 | 백업 JSON의 객체에서 이름이 중복된 필드는 거부한다. 이전 형식에서 생략 가능한 필드는 허용한다. | [CloudJson](Planner/CloudJson.cs) |
| 인증 | Notion 승인 대기 조회는 로그인당 1초 간격, 서버 전체는 1초 구간당 512회로 제한한다. 연결 정보와 암호가 들어 있는 레코드의 자동 문자열 변환을 제한한다. | [Notion 서버](NotionBroker/Program.cs), [승인 관리](NotionBroker/PendingLogins.cs) |

## 운영 전 확인

- 백업 암호는 .daycarry 사본에 적용된다. 파일 접근 권한은 같은 계정의 다른 프로그램이나 관리자 권한까지 차단하지 않는다. 암호를 분실하면 암호화한 백업은 복구할 수 없다.
- DayCarry는 폴더에 사본을 저장한 시점까지 확인한다. Google Drive 같은 외부 프로그램이 업로드한 결과는 해당 프로그램에서 확인한다.
- 실계정 로그인, 두 기기의 왕복 동기화, 공개 서버 배포는 진행하지 않았다. 공개 전에는 테스트 계정으로 확인하고 [서버 운영 지침](NotionBroker/README.md)에 따라 HTTPS와 프록시 로그에서 인증 정보가 제외되는지 점검한다.
- 프로젝트 전용 SDK 10.0.405는 Microsoft 배포 목록의 SHA-512와 대조했다. Windows x64 앱은 런타임 10.0.16을 포함한다. 패치 시 로컬 SDK도 갱신하고 앱을 다시 빌드·배포한다. 서버에는 지원 중인 ASP.NET Core 10 런타임이 필요하다. [Microsoft 지원 주기](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)와 [배포 방식](https://learn.microsoft.com/en-us/dotnet/core/deploying/)을 참고한다.

## 검수 방법

시작프로그램 등록 없이 프로젝트 루트에서 아래 순서로 실행한다. WPF 검수는 임시 기록과 모의 HTTP 응답을 사용한다. 서버 검수는 가상 시간으로 승인 상태를 확인하며 외부 연결을 열지 않는다.

```powershell
$sdk = if (Test-Path -LiteralPath '.\.tools\dotnet\dotnet.exe') { '.\.tools\dotnet\dotnet.exe' } else { 'dotnet' }
.\Install.ps1 -BuildOnly
& $sdk build .\NotionBroker\NotionBroker.csproj -c Release
.\tests\Run.ps1 -Run
& $sdk run --project .\tests\BrokerSecurity\BrokerSecurity.csproj -c Release
```

선택 폴더의 자동 사본, 비밀번호 검증, 복원, 폴더 복구 후 재시도는 [폴더 백업 검사](tests/FolderBackupChecks.cs)에 있다. 검수 결과와 로컬 SDK는 소스 배포 대상에서 제외한다. 현재 저장소에서는 위 명령으로 새 검수 결과를 만들 수 있다.

보안 설계는 [OWASP 저장 암호화](https://cheatsheetseries.owasp.org/cheatsheets/Cryptographic_Storage_Cheat_Sheet.html), [로그 기록](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html), [RFC 8252](https://www.rfc-editor.org/rfc/rfc8252.html), [ASP.NET Core 요청 제한](https://learn.microsoft.com/en-us/aspnet/core/performance/rate-limit?view=aspnetcore-10.0)을 참고했다.
