# CS2MCP — Cities: Skylines II용 MCP 서버

[English](README.md) | [简体中文](README.CHS.md) | [正體中文](README.CHT.md) | [日本語](README.JPN.md) | 한국어

CS2MCP는 MCP 클라이언트가 실행 중인 Cities: Skylines II와 상호작용할 수 있게 해 주는 MCP 서버이자 게임 내 모드입니다. 도시 데이터 조회, 카메라 제어, 스크린샷 촬영, 도로와 건물 건설, 구역 지정, 재정과 정책 관리, 시뮬레이션 시간 제어, 그리고 직접 만든 에셋을 가져와 편집하고 Paradox Mods에 배포하기 위한 도구를 제공합니다.

## 구조

```
MCP 클라이언트
      │  MCP (stdio)
      ▼
cs2-mcp  (mcp-server/, Node.js 프로세스)
      │  HTTP, 로컬 전용 127.0.0.1:8642
      ▼
CS2MCP 브리지 모드  (CS2MCP.Bridge/, 게임 프로세스 내부)
      │  모든 ECS 읽기/쓰기는 시뮬레이션 메인 스레드에서 실행
      ▼
Cities: Skylines II
```

- 게임 내 모드(C#): 게임 프로세스 안에서 127.0.0.1에 바인딩된 `TcpListener`로 최소한의 HTTP 서버를 실행합니다. 요청은 리스너 스레드가 대기열에 넣고, `SystemUpdatePhase.UIUpdate`에 등록된 ECS 시스템이 시뮬레이션 메인 스레드에서 실행합니다(일시정지 중에도 동작). 건설은 게임 고유의 정의/검증/적용 파이프라인을 사용하는 커스텀 `ToolBaseSystem`을 거치고, 철거는 불도저 파이프라인을 거칩니다. 게임의 검증을 우회해 엔티티를 변경하지 않습니다.
- MCP 서버(TypeScript): stdio 전송으로 받은 MCP 도구 호출을 브리지 모드에 보내는 HTTP 요청으로 변환합니다.

## 요구 사항

- Windows + Cities: Skylines II(Steam)
- .NET SDK 8.0 이상(모드 빌드용)
- Node.js 18 이상(MCP 서버 실행용)

## 빌드 및 설치

```powershell
# 1. 게임 내 모드 빌드(게임의 로컬 Mods 폴더에 자동 배포)
dotnet build CS2MCP.Bridge\CS2MCP.Bridge.csproj

# 2. MCP 서버 빌드
cd mcp-server
npm install
npm run build
```

모드는 `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\CS2MCP\`에 배포되며 게임을 시작하면 자동으로 로드됩니다. Paradox Mods에 게시할 필요가 없습니다. 일시적으로 비활성화하려면 폴더 이름을 `.CS2MCP`로 바꾸세요.

### 게임 경로 설정

모드를 빌드할 때 게임 폴더의 어셈블리를 참조합니다. 경로는 다음 순서로 찾으며, 먼저 일치하는 것을 사용합니다.

1. 명령줄: `dotnet build -p:GamePath="X:\...\Cities Skylines II"`
2. `CS2_PATH` 환경 변수
3. `CSII_INSTALLATIONPATH` 환경 변수(공식 모딩 툴체인이 설정)
4. 일반적인 Steam 라이브러리 위치 자동 탐색(`C:\Program Files (x86)\Steam`, 자주 쓰는 드라이브의 `Steam` / `SteamLibrary`)

게임을 찾지 못하면 원인을 알리는 오류와 함께 빌드가 실패합니다. 설정 예시:

```powershell
setx CS2_PATH "D:\Steam\steamapps\common\Cities Skylines II"
```

### 런타임 환경 변수(.env 지원)

MCP 서버는 [dotenv](https://github.com/motdotla/dotenv)로 `mcp-server/.env`를 읽습니다(`.env.example` 참고).

| 변수 | 적용 대상 | 기본값 | 설명 |
|---|---|---|---|
| `CS2_BRIDGE_URL` | MCP 서버 | `http://127.0.0.1:8642` | 브리지 모드의 주소 |
| `CS2MCP_PORT` | 게임 프로세스 | `8642` | 브리지 수신 포트(두 값을 함께 변경) |
| `CS2MCP_TOKEN` | 게임 프로세스와 MCP 서버 | *(미설정)* | `X-CS2MCP-Token`으로 전송하는 선택적 공유 비밀 값. 게임 쪽에 설정하면 `/ping`을 제외한 모든 경로에 필요합니다. 이와 별개로 `Origin` 헤더가 있거나 `Host`가 루프백이 아닌 요청은 항상 거부되며, 상태를 변경하는 경로에는 POST가 필요합니다 |
| `CS2_PATH` | 빌드 시 | 자동 탐색 | 게임 설치 폴더 |

## 클라이언트 설정

이 서버는 stdio 전송을 사용하며, 이를 지원하는 모든 MCP 클라이언트에서 동작합니다. 빌드한 뒤 클라이언트의 MCP 설정에 추가하세요. 많은 클라이언트가 다음 형식을 사용합니다.

```json
{
  "mcpServers": {
    "cs2": {
      "command": "node",
      "args": ["<저장소 경로>\\mcp-server\\dist\\index.js"]
    }
  }
}
```

클라이언트의 설정 형식이 다르다면 명령을 `node`로 지정하고 `mcp-server\dist\index.js`의 경로를 인수로 전달하세요.

프로젝트 단위 설정을 읽는 클라이언트를 위해, 저장소 루트에도 `cs2` 서버를 등록하는 [.mcp.json](.mcp.json)이 있습니다.

게임을 실행하고 세이브를 불러온 상태에서 "우리 도시의 재정 상태는 어때?", "강가에 주거 구역을 지정해 줘", "공업 지역과 고속도로를 잇는 도로를 지어 줘"와 같이 요청할 수 있습니다.

## 도구 목록(116개)

### 상태 및 화면

| 도구 | 설명 |
|---|---|
| `cs2_ping` | 브리지 동작 여부, 모드 버전, 게임 모드(로딩 중에도 응답) |
| `cs2_list_mods` | 불러온 코드 모드(버전, 상태, 로드 오류)와 활성 Paradox Mods 플레이셋의 모드 목록 |
| `cs2_list_playsets` / `cs2_activate_playset` | Paradox Mods 플레이셋 목록, 동기화 상태, 받지 않은 모드 수 / 다른 플레이셋으로 전환(메인 메뉴에서만 가능, 전환 후 게임 재시작 필요) |
| `cs2_add_mods_to_playset` | 모드를 ID로 플레이셋에 추가(메인 메뉴에서만 가능) |
| `cs2_game_state` | 모드, 도시 이름, 일시정지/속도, 게임 내 날짜와 시간 |
| `cs2_city_overview` | 인구, 행복도, 건강, 자금, XP, 날짜 |
| `cs2_screenshot` | 현재 화면을 PNG로 촬영(프레임 끝에서 캡처, 기본 너비 1280px). `clean=true`이면 게임 UI를 제외 |
| `cs2_get_camera` / `cs2_set_camera` | 카메라 읽기/쓰기(기준점/각도/줌). `cs2_screenshot`과 함께 사용해 구도를 잡습니다 |

### 도시 데이터

| 도구 | 설명 |
|---|---|
| `cs2_demand` | RCI 수요와 수요 요인(내부 0-255 척도, 시뮬레이션이 진행될 때만 갱신) |
| `cs2_budget` | 예산 내역: 수입 14개 / 지출 15개 항목 |
| `cs2_city_services` | 전기, 상하수도, 쓰레기 상태 |
| `cs2_labor` | 고용, 실업, 학력별 일자리, 연령 구조 |
| `cs2_statistics` | 60개 이상 통계의 시계열(게임 내 하루당 32개 표본) |
| `cs2_terrain` | 맵 전체 높이맵 + 수심 격자 |
| `cs2_gridmap` | 게임 고유의 셀 맵 레이어: 지가, 토양/대기/소음 오염, 지하수 |
| `cs2_zoning` | 구역 요약(구역 유형별 사용 중/비어 있음) |
| `cs2_notifications` | 월드에 표시되는 모든 경고 아이콘(전기/수도 없음, 버려짐 등)과 대상 엔티티 |
| `cs2_traffic` | 도시 전체 교통 흐름, 가장 막히는 도로(흐름 %, 교통량, 하루 4개 시간대)와 교통 병목. 게임 자체 수치를 사용 |
| `cs2_vehicles` | 유형과 목적지별 주행 차량 집계, 정지한 차량이 기다리는 대상, 교통을 막고 있는 대기열의 선두, 교착 순환 |
| `cs2_road_graph` | 특정 지역의 도로 구간과 교차로, 방향, 흐름, 신호등(선택 시 역 선로를 포함한 모든 네트워크) |
| `cs2_production` | 경제 > 생산 탭의 자원별 정보: 생산, 소비(기업 투입, 가구, 상업/공업/사무, 유지), 흑자 또는 적자, 수입/수출, 저장량과 용량 |
| `cs2_resources` | 천연자원 격자(비옥도, 광석, 석유, 어류는 게임의 셀 맵, 산림은 나무의 목재량 기준)와 총량 및 가장 풍부한 군집 |
| `cs2_inspect` | 단일 엔티티의 상세 정보(거주자/직원/상태 플래그). 건물은 입구와 자체 보도가 도로에 연결된 상태, 그 보도 위의 보행자도 표시 |

### 건설

| 도구 | 설명 |
|---|---|
| `cs2_find_prefabs` | 건물/도로/네트워크/나무/소품 프리팹을 이름으로 검색 |
| `cs2_place_building` | 건물/나무 배치(지형에서 높이 산출, 회전, 게임 자체 검증) |
| `cs2_build_road` | 모든 네트워크 구간: 직선 / `cx,cz`를 이용한 곡선 / `e1,e2`를 이용한 고가(교량, 램프) |
| `cs2_upgrade_road` | 도로 업그레이드: 잔디/나무/넓은 보도/방음벽/주차/조명/중앙분리대 |
| `cs2_set_junction_control` | 교차로를 신호등, 신호 없음, 전 방향 정지 또는 게임 기본값으로 설정(교차로 도구의 노드 업그레이드) |
| `cs2_replace_road` | 기존 구간의 도로 유형을 그 자리에서 변경(도로 도구의 교체 모드): 고속도로 확장, 일방통행 전환 |
| `cs2_replace_net` | 도로나 선로 구간을 같은 계열의 다른 프리팹으로 그 자리에서 업그레이드(예: Twoway Train Track을 Double Train Track으로, 지하철 선로). 구간별 검증, dryRun, 최대 30개 |
| `cs2_connect_road` | 끝점이 기존 교차로에 스냅되거나 기존 구간을 분할하는 도로 또는 선로 건설(도로 도구의 스냅과 동일). 높이거나 낮출 수 있음 |
| `cs2_build_grid` / `cs2_grid_status` / `cs2_cancel_grid` | 격자 도로망 전체를 하나의 백그라운드 작업으로 건설(주요/중간/보조 도로, 원형 제외 영역, 기존 도로 건너뛰기, 수면 위 교량, 사용 중인 셀을 보존하는 선택적 구역 지정). 진행 상황 조회와 취소 가능. `dryRun`으로 계획 미리보기 |
| `cs2_tool_status` | 활성 건설 도구, 대기 중인 단계, 감시 시스템의 복구 횟수 |
| `cs2_prefab_info` | 건물의 부지, 크기, 배치 규칙, 비용 또는 네트워크의 너비와 레이어 |
| `cs2_place_shoreline` | 항구, 펌프 등 물가 건물을 게임의 배치 도구처럼 물가에 스냅해 배치 |
| `cs2_place_roadside` | 역, 차고지 또는 서비스 건물을 도로 구간에 맞붙여 도로를 향하게 배치 |
| `cs2_specialized_area` | 특화 산업 플레이스홀더와 기존 채취 구역 조회. 농업/임업/광석/석유/어업 플레이스홀더 건물을 도로에 붙여 배치(게임이 선택한 채취 건물과 채취 구역 포함). 게임의 구역 도구처럼 채취 구역을 다각형으로 그리거나 다시 그리기(모양, 겹침, 건물과의 거리는 게임이 검사) |
| `cs2_buildings_near` | 특정 지점 주변 건물의 종류, 부지, 방향. 빈자리나 치울 대상을 찾을 때 사용 |
| `cs2_zone_area` / `cs2_list_zones` | 사각형 구역 지정(`None`은 해제) 및 구역 유형 목록 |
| `cs2_demolish` | 건물/구간/나무/지구 철거(불도저 파이프라인) |
| `cs2_list_buildings` / `cs2_list_roads` / `cs2_list_objects` | 엔티티 목록(ID, 좌표) |

`cs2_zone_area`에는 사각형 좌표 네 개(`x1`, `z1`, `x2`, `z2`)를 모두 지정하거나,
중심(`x`, `z`)과 `radius`(정사각형 한 변의 절반, 기본 32m)를 지정합니다. 중심 방식은
원이 아니라 정사각형을 선택합니다. 기본적으로 기존 구역을 대체하며, 구역이 없는 셀만
칠하려면 `overwrite=false`를 사용하세요. `zone="None"`은 항상 기존 구역을 해제합니다.

격자 구역 지정은 게임의 임시 블록/적용 흐름을 사용하며, 사용 중인 셀과 제외된 셀을
보존합니다. 상태의 `cellsSubmitted`는 요청한 셀 편집 수이며, 실제 성장이 확인된 수가
아닙니다. 다른 도시를 불러오면 격자 작업은 실패합니다. 결과를 알 수 없는 도로 작업은
자동으로 재시도하지 않으므로, 다시 시도하기 전에 상태를 확인하세요.
`cs2_connect_road dryRun=true`는 건설하지 않고 스냅 결과를 미리 보여 줍니다.

회귀 검사: `cd mcp-server && npm test`. 저장소 루트에서
`pwsh -File tests/bridge-regressions.ps1`을 실행하면 게임을 켜지 않고 격자 계획을 검사합니다.

### 에셋 편집과 배포

| 도구 | 설명 |
|---|---|
| `cs2_editor_place_asset` | 열려 있는 에셋 에디터에서 지정한 좌표나 카메라가 보는 지점에 건물/나무/소품 배치 |
| `cs2_editor_time` | 열려 있는 에디터나 도시에 보이는 시각 조회, 설정, 초기화(조명만 바뀌며 저장되지 않음) |
| `cs2_check_import` | 가져오기 전에 모델 폴더(FBX + 텍스처)가 에셋 파이프라인의 이름 및 구성 규칙에 맞는지 검사 |
| `cs2_import_asset` / `cs2_import_status` | 게임 자체의 가져오기 파이프라인으로 소품이나 건물 하나를 백그라운드에서 가져오기. 기존 에셋의 속성을 복사할 수 있으며, 요청하지 않으면 덮어쓰지 않음 |
| `cs2_get_asset_properties` / `cs2_set_asset_properties` | 에디터에서 모든 건물과 소품의 속성 조회. 직접 만든 에셋은 세대수, XP, 구역, 자원, 비용을 바꾸거나 시그니처 건물로 전환해 저장(전체 검증, 드라이 런 지원) |
| `cs2_get_asset_subobjects` / `cs2_set_asset_subobjects` | 에셋에 포함된 소품과 마커의 위치 조회. 직접 만든 에셋에는 추가/삭제 가능(예: 입구의 `Pedestrian Spawn Location`, 드라이 런 지원) |
| `cs2_get_asset_paths` / `cs2_set_asset_path` | 에셋에 포함된 네트워크 조회. 직접 만든 에셋에는 추가/삭제 가능(예: 입구에서 부지의 도로 쪽까지 잇는 `Invisible Pedestrian Path`, 드라이 런 지원) |
| `cs2_plan_asset_path` | 입구에서 부지 가장자리까지 1층 벽을 피해 가는 길을 찾아 작은 지도와 함께 표시. 아무것도 변경하지 않음 |
| `cs2_get_asset_text` / `cs2_set_asset_text` | 에셋의 표시 이름과 설명 조회. 직접 만든 에셋에는 언어별로 설정 가능(드라이 런 지원) |
| `cs2_deploy_asset` | 위 작업을 한 번에 처리: 건물 폴더를 가져오거나 갱신한 뒤 부지 크기, 종류별 설정(아파트, 주상복합, 상업, 오피스), 이름, 아이콘, 스폰 지점, 경로까지 설정(드라이 런 지원) |
| `cs2_deploy_assets` | JSON 목록에 적힌 모든 건물을 같은 방식으로 차례로 처리. 오래 걸리면 여러 번에 나눠 호출하며, 한 채가 실패해도 나머지는 계속 진행. 목록의 상대경로는 목록 파일이 있는 폴더 기준 |
| `cs2_set_asset_icon` | 이미지를 에셋의 메뉴 아이콘과 시그니처 해금 그림으로 설정 |
| `cs2_build_asset_package` | 직접 만든 에셋을 하나 이상 묶어 업로드 없이 패키지(.cok)로 만들기 |
| `cs2_paradox_mods_info` | 내 모드 목록, 사용할 수 있는 태그, 특정 모드의 온라인 상태와 공개 범위 조회(읽기 전용) |
| `cs2_upload_assets` | 직접 만든 에셋을 하나 이상 묶어 새 모드로 업로드(따로 요청하지 않으면 **비공개**)하거나 기존 모드 업데이트(드라이 런 지원) |
| `cs2_publish_status` | 가장 최근의 패키지, 업로드, 공개 범위 변경 작업의 진행 상황과 결과 |
| `cs2_set_mod_visibility` | 내 모드를 비공개, 숨김, 일부 공개(링크), 공개 중 하나로 변경 |
| `cs2_set_mod_title` | 올린 내 모드의 제목만 변경 |

이 도구들은 열려 있는 에셋 에디터에서 동작합니다. 업로드에는 게임에 로그인된 Paradox 계정을 사용합니다. 새 모드는 항상 숨김(hidden) 상태로 만들어지며, Paradox Mods의 처리가 끝나면 요청한 공개 범위(기본값은 비공개)로 바뀝니다. Paradox는 생성형 AI 사용을 밝히도록 요구하므로 `aiTags`와 `aiDisclosure`를 사용하세요.

### 재정 및 정책

| 도구 | 설명 |
|---|---|
| `cs2_get_taxes` / `cs2_set_tax` | 네 가지 구역 분류의 세율(게임 한도 내로 제한) |
| `cs2_resource_tax` | 생산 자원 하나(예: Minerals)의 공업 세율을 조회 또는 설정하거나 전체 목록 조회 |
| `cs2_policies` / `cs2_set_policy` | 도시 정책(현지화된 이름 포함) |
| `cs2_service_budgets` / `cs2_set_service_budget` | 서비스별 예산 슬라이더 50-150% |
| `cs2_get_fees` / `cs2_set_fee` | 서비스 요금(전기/수도/의료/교육 등) |
| `cs2_get_loan` / `cs2_set_loan` | 대출 / 상환 |
| `cs2_list_districts` / `cs2_create_district` | 지구 목록 / 지구 다각형 그리기 |
| `cs2_district_detail` / `cs2_reshape_district` | 지구의 다각형 노드, 면적, 이름, 정책 / 게임의 구역 도구로 다각형 다시 그리기(검증 포함) |
| `cs2_rename_district` / `cs2_delete_district` | 지구 이름 변경 / 불도저 파이프라인으로 지구 삭제 |
| `cs2_district_policies` / `cs2_set_district_policy` | 지구 정책 |
| `cs2_tiles_info` | 보유한 맵 타일 / 유지비 정보 |
| `cs2_list_map_tiles` / `cs2_buy_map_tiles` | 타일 목록(소유 여부, 자연 특성, 남은 허가 수) / 게임 자체의 구매 로직으로 타일 구매(가격, 허가, 자금은 게임이 검사) |

### 대중교통

| 도구 | 설명 |
|---|---|
| `cs2_list_transit_stops` | 정류장의 유형, 이름, 위치, 소속 역, 연결된 도로, 경유 노선. `airplane`은 공항 게이트(여객 또는 화물)와 맵의 항공 외부 연결을 조회 |
| `cs2_place_transit_stop` | 오브젝트 도구 파이프라인으로 도로변 버스/트램 정류장 배치(게임이 연결, 스냅, 검증) |
| `cs2_create_transit_line` | 노선 도구 파이프라인으로 정류장을 순서대로 잇는 노선 생성(ID, 역 건물 또는 정류장에 스냅되는 지점). 게임의 경로 탐색을 기다리며, 도달할 수 없는 구간은 거부 |
| `cs2_create_route` | 게임의 항공 노선 및 화물 경로 도구처럼 공항 게이트나 화물 주기장, 화물 터미널, 항구, 외부 연결을 잇는 여객 항공 노선 또는 항공기/열차/선박 화물 경로 생성 |
| `cs2_list_transit_lines` | 노선별 교통 패널 수치(정류장, 차량, 탑승객, 이용률, 길이, 운행 시간대)와 선택적인 정류장별 대기 승객 |
| `cs2_delete_transit_line` | 게임의 삭제 버튼과 똑같이 노선 삭제 |
| `cs2_line_policies` / `cs2_set_line_policy` | 노선 정책(요금, 차량 수 등) 조회 및 노선 패널과 같은 방식으로 설정 |
| `cs2_line_vehicles` / `cs2_set_line_vehicles` | 노선에 사용할 수 있는 차량 모델과 정원 조회, 노선 패널의 차량 선택처럼 새 차량에 사용할 모델 선택 |

### 시간 및 기타

| 도구 | 설명 |
|---|---|
| `cs2_set_simulation` | 일시정지 / 속도 설정(0-8) |
| `cs2_run_simulation` | 시간 지정 실행: 게임 내 N시간을 시뮬레이션한 뒤 자동 일시정지(기본적으로 진행을 막는 마일스톤 팝업을 닫음) |
| `cs2_wait_simulation` | 시뮬레이션이 다시 일시정지될 때까지 대기(예: 시간 지정 실행 완료). 호출당 실제 시간 최대 55초(기본 50초) 대기 후 게임 상태와 도시 개요 반환. 팝업이 게임을 막고 있으면 일찍 반환 |
| `cs2_popups` | 진행을 막는 팝업의 상태: 대기 중인 마일스톤/시그니처 대화상자, 강제 일시정지 이유 |
| `cs2_dismiss_popups` | 열려 있는 마일스톤/시그니처 팝업 닫기(강제 일시정지 해제) |
| `cs2_set_popups` | 게임 진행을 막는 팝업을 끄거나 모드가 자동으로 닫도록 설정 |
| `cs2_save_game` | 저장 실행(대규모 변경 전에 권장) |
| `cs2_list_saves` / `cs2_load_save` | 저장 목록 조회 / ID로 저장 불러오기(저장하지 않은 진행 상황은 사라지며, 치트 옵션을 사용한 저장은 `allowCheats`가 true일 때만 불러옴) |
| `cs2_list_maps` / `cs2_new_game` | 새 도시에 쓸 수 있는 맵과 건물 테마 목록 / 일반 규칙으로 새 도시 시작. 도시나 에디터가 열려 있으면 `discardUnsaved` 필요 |
| `cs2_launch_game` / `cs2_quit_game` | Paradox 런처 없이 게임을 에디터, 마지막 저장, 메인 메뉴로 시작(Windows, Steam 실행 필요) / 정상 종료. 도시나 에디터가 열려 있으면 `discardUnsaved` 필요 |

## 문제 해결

- `cs2_ping`에 연결할 수 없음: 모드가 로드되지 않았습니다. `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Logs\CS2MCP.log`를 확인하세요(`bridge listening on ...`이 있어야 합니다). 파일이 없다면 `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Player.log`를 확인하세요.
- 409 no city loaded: 아직 메인 메뉴입니다. 먼저 세이브를 불러오세요.
- 시뮬레이션이 계속 일시정지되거나 `cs2_run_simulation`이 동작하지 않음: 마일스톤 또는 시그니처 건물 팝업이 열려 있습니다. 팝업이 열려 있는 동안 게임은 매 프레임 속도를 0으로 고정합니다. 이때 `cs2_game_state`는 `forcedPause: "popup"`을 표시합니다. `cs2_dismiss_popups`로 닫거나 `cs2_set_popups blocking=false`로 비활성화하세요.
- 잠금 상태가 잘못된 것처럼 보임: 불러온 뒤 일시정지를 한 번 잠깐 해제하세요(시뮬레이션이 진행되기 전에는 잠금 관련 엔드포인트가 `stalenessWarning`을 반환합니다).
- 포트 충돌: 게임 프로세스에 `CS2MCP_PORT`를 설정하고, `.env`의 `CS2_BRIDGE_URL`도 같은 포트로 바꾸세요.

## 알려진 제한 / 로드맵

- 지형 편집은 아직 구현되지 않았습니다
- 대중교통: 버스/트램 정류장은 도로변에 배치할 수 있습니다. 열차/지하철 정류장은 역 건물이므로 `cs2_place_building`으로 배치한 뒤 선로로 연결해야 합니다. 같은 유형의 차고지가 있고 시뮬레이션이 진행 중일 때만 노선에 차량이 배정됩니다
- 램프는 구간의 끝점(노드)에서만 연결할 수 있습니다. 구간 중간에 매끄럽게 합류하는 것은 아직 지원하지 않습니다
- 스크린샷은 게임이 현재 렌더링하는 화면을 캡처합니다. 도로 도구 패널이 열려 있으면 도로가 흰색 윤곽선으로 표시됩니다

## 고지 및 크레딧

- 이 프로젝트는 비공식 커뮤니티 모드이며 Colossal Order 또는 Paradox Interactive와 관련이 없습니다.
- `CS2MCP.Bridge/CreateDefinitions.cs`는 [LineTool-CS2](https://github.com/algernon-A/LineTool-CS2)(Apache-2.0, © algernon)에서 이식했으며, 디컴파일한 게임 코드에서 파생된 부분을 포함하고 있어 Paradox Interactive 사용자 계약의 적용을 받습니다.
- CS2 모딩 커뮤니티에 감사드립니다. 이 프로젝트는 LineTool, InfoLoom, Traffic, unity-mcp 등의 공개 코드를 참고했습니다.

## 라이선스

[Apache-2.0](LICENSE)
