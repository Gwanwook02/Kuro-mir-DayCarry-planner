# DayCarry Notion 연결 서버

앱 운영자가 직접 호스팅하는 ASP.NET Core 10 서비스입니다. 운영자가 Notion 공개 OAuth 통합을 한 번 등록하면 일반 사용자는 브라우저에서 로그인하고 공유할 페이지를 고릅니다. 클라이언트 비밀값은 서버에서만 사용합니다.

## 운영자 설정

1. 전용 HTTPS 주소를 준비합니다. 아래에서는 `https://auth.example.org`를 사용합니다. 실제 도메인으로 바꾸세요. 하위 경로, 쿼리, 사용자 정보, 프래그먼트는 지원하지 않습니다.
2. [Notion 개발자 포털](https://app.notion.com/developers/connections)에서 OAuth 통합을 만들고 공개 배포용으로 설치 범위를 **Any workspace**로 선택합니다. 콘텐츠 읽기, 삽입, 수정 권한을 켭니다.
3. Redirect URI에 `https://auth.example.org/oauth/callback`을 등록합니다. 앱과 서버가 같은 주소를 사용해야 하며 마지막에 슬래시를 붙이지 않습니다. [Notion 공식 승인 절차](https://developers.notion.com/guides/authorization/overview)를 참고하세요.
4. 서버 프로세스에 다음 환경 변수를 설정합니다. 비밀값은 호스팅 서비스의 비밀 저장소에서 주입하세요. 소스, 앱 설치 파일, 명령 기록에 남기지 마세요.

| 서버 환경 변수 | 값 |
| --- | --- |
| `NOTION_CLIENT_ID` | 통합 설정의 OAuth Client ID |
| `NOTION_CLIENT_SECRET` | 통합 설정의 OAuth Client Secret |
| `NOTION_BROKER_URL` | 공개 주소 `https://auth.example.org` |
| `ASPNETCORE_URLS` | 같은 호스트에서 HTTPS 프록시를 쓸 경우 `http://127.0.0.1:5182` |

## 빌드와 배포

.NET 10 SDK가 있는 환경에서 이 폴더를 기준으로 빌드합니다. 별도 NuGet 패키지는 필요하지 않습니다. 프로젝트 전용 SDK를 쓸 때는 아래 명령의 dotnet 대신 `..\.tools\dotnet\dotnet.exe`를 사용하세요.

```powershell
dotnet publish .\NotionBroker.csproj -c Release -o .\publish
```

배포할 때는 출력 폴더를 ASP.NET Core 10 런타임이 설치된 서버에 복사하고 그 폴더에서 `dotnet NotionBroker.dll`을 서비스로 실행합니다. 진행 중인 로그인은 프로세스 메모리에만 있으므로 한 인스턴스로 운영하세요. 재시작하면 진행 중인 로그인만 다시 시작해야 합니다.

- 공개 접속에는 HTTPS를 사용합니다. 같은 호스트에 프록시를 두면 외부 요청은 HTTPS에서만 받고, 원래 `Host`를 유지하며 `X-Forwarded-Proto`를 `https`로 덮어쓰세요. 프록시에서 내부 루프백 포트로 전달하고 외부에 내부 포트를 노출하지 마세요. Kestrel에서 직접 TLS를 처리할 수도 있습니다.
- **로그 설정을 먼저 점검하세요.** Notion은 콜백 쿼리에 임시 인가 코드와 상태값을 보냅니다. 서버 기본 로그는 꺼져 있습니다. 프록시·호스팅·모니터링에서도 전체 요청 URL, 쿼리, 헤더, 요청 및 응답 본문 기록과 캐싱을 끕니다. 프록시에서 IP별 요청 수도 제한하세요.
- 개발용 HTTP는 `localhost`, `127.0.0.1`, `[::1]`에서만 허용합니다. 개발용 주소도 Notion에 동일한 콜백을 등록할 수 있어야 합니다.

## 앱 연결

사용자에게 신뢰할 수 있는 공개 주소만 안내하세요. 앱의 **Notion 연결 → 브라우저에서 로그인 (OAuth)** 에서 **연결 서버 주소**에 `https://auth.example.org`를 입력합니다. 앱 실행 전에 선택 사항인 `DAYCARRY_NOTION_BROKER` 환경 변수에 같은 주소를 넣으면 기본값으로 표시됩니다.

사용자가 앱에서 선택한 상위 페이지를 브라우저에서도 허용한 뒤, 직접 시작한 연결인지 확인하면 앱이 결과를 받습니다. 다른 사람이 보낸 승인 링크는 취소하세요.

## 동작과 제한

- 앱은 매번 256비트 난수를 만들고 `POST /oauth/start`에 SHA-256 해시만 보냅니다. 서버는 별도의 무작위 `state`를 발급합니다. 앱은 Notion의 고정 승인 주소를 엽니다.
- `GET /oauth/callback`은 상태값을 한 번만 받습니다. 브라우저에서 `POST /oauth/confirm`으로 확인한 뒤 앱이 `POST /oauth/poll` 본문에 검증값을 보내면 서버가 [인가 코드를 교환](https://developers.notion.com/reference/create-a-token)합니다. 토큰은 앱에 대한 HTTPS 응답 본문으로만 반환합니다. 서버는 토큰을 영구 보관하지 않지만 교환과 갱신 중에는 토큰을 처리합니다.
- 앱은 2초마다 확인하고 5분 후 중단합니다. 로그인 요청은 최대 512개까지 보관하며 만료된 요청은 30초마다 정리합니다. 로그인 시작과 갱신은 합쳐서 서버 전체에서 분당 60회까지 허용합니다.
- 승인 대기 중인 로그인은 올바른 검증값으로 조회한 시점부터 1초 이내에 다시 조회하면 HTTP 429를 반환합니다. 승인·거절 결과는 즉시 한 번만 받습니다. 서버 전체의 결과 조회 한도는 1초 구간당 512회입니다. 이 한도와 별도로 프록시에서 사용자별 요청 빈도를 제한하세요.
- `POST /oauth/refresh`는 [Notion 토큰 갱신](https://developers.notion.com/reference/refresh-a-token) 결과를 반환합니다. 앱은 새 토큰 쌍을 함께 저장해야 합니다. `expires_in`이 없으면 `ExpiresAt`은 `DateTimeOffset.MaxValue`이며 데이터 API가 401을 반환할 때 갱신합니다. 갱신 토큰이 없거나 교환·갱신 중 응답을 잃은 경우 다시 로그인해야 할 수 있습니다.
