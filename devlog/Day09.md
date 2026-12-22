# [Day 09] Ex010 "단일 차선 협로 양 끝에서 적재 로봇과 공차 로봇이 동시에 진입하려 할 때"

> [!NOTE]
> 현장 상황: 5층 오피스의 단일 차선 협로(`ZONE_CORR_5F`: `CORR_W ↔ CORR_E`, 동시 통과 허용 1대) 양쪽 입구에 VIP 긴급 화물을 적재한 `AMR-01`(서측 입구 `CORR_W`, 우선순위 `100`)과 하역 완료 후 공차 복귀 중인 `AMR-02`(동측 입구 `CORR_E`, 우선순위 `20`)가 동시에 도달함. 보행자 간섭이나 승강기 대기 시간 변동으로 초기 배차 타임슬롯이 어긋나면서, 물리적으로 교행이 불가능한 외길 구간에 양방향 통과 요청이 동시에 맞물린 경합 상태임

---

## 1. 방어 OFF — 구간 상호 배제(`Mutex`) 미적용 및 양방향 동시 승인으로 인한 협로 정면 교착(`Head-on Deadlock`)
> [!CAUTION]
> 방어 OFF: 관제 서버(ROP)가 단일 차선 구간의 점유 잠금(`Mutex`)과 미션 우선순위 중재 없이 양측 로봇에 서로 반대 방향의 협로 통과 `Base`(`CORR_W→CORR_E→N4` 및 `CORR_E→CORR_W→N2`, `updateId: 2`)를 동시에 허가함. 외길 내부로 마주 보고 진입한 두 로봇이 복도 중앙에서 온보드 안전 LiDAR로 서로를 감지해 비상 정지(`E-STOP`)하지만, 협로 폭 한계로 옆으로 비키거나 장거리 후진할 수 없어 작업자가 수동 개입할 때까지 무한 대치하는 정면 교착(`HEAD_ON_STANDOFF_DEADLOCK`) 사고 발생

<p align="center">
  <img src="./images/10OFF.gif" width="820" alt="방어 OFF 시연" />
</p>

---

## 2. 방어 ON — 미션 우선순위 기반 회피 포켓(`POCKET_1`) 선행 퇴피 검증 및 협로 `Mutex` 독점 제어
> [!TIP]
> 방어 ON: 관제 서버가 협로 진입 직전 양방향 경합을 감지하고 미션 우선순위(`100 > 20`)를 비교하여 고순위 `AMR-01`을 서측 입구(`CORR_W`)에 일시 홀딩한 뒤, 저순위 공차 로봇 `AMR-02`에 인접 회피 포켓(`CORR_E→POCKET_1`) 대피 오더(`updateId: 2`)를 먼저 하달함. VDA 5050 `state` 보고를 통해 포켓 안착(`lastNodeId == POCKET_1`)을 검증한 직후에만 `ZONE_CORR_5F` 구간 `Mutex`를 잠가 `AMR-01`의 단독 통과(`CORR_W→CORR_E→N4`)를 승인하며, 협로 진출(`lastNodeId == N4`) 확인 즉시 `Mutex`를 해제하고 대기 중이던 `AMR-02`의 본선 복귀 주행(`updateId: 3`, `POCKET_1→CORR_E→CORR_W→N2`)을 재개함

<p align="center">
  <img src="./images/10ON.gif" width="820" alt="방어 ON 시연" />
</p>

---
### 실제 현장과 다른 점: 실제 VDA 5050의 예정 경로(`Horizon`) 및 `newBaseRequest` 플래그 기반 실시간 이벤트 트리거 대신 양측 입구 도달 직후 `ArbitrateSingleLaneCorridorAsync()`를 호출해 경합 중재를 재현했으며,<br/>실제 2D 물리 주행 엔진 대신 `AmrAgent`의 경유 간선(Hop) 순차 검사 루프와 `OnBeforeNodeArrivalAsync` 훅으로 단일 차선 동시 진입 시 정면 조우(`E-STOP`) 여부를 판정함
---

### **요약:** 현장 변수로 초기 경로 시간표가 어긋나 단일 차선 병목 구간에서 양방향 조우가 발생하더라도, 미션 우선순위 기반의 회피 포켓(`POCKET_1`) 퇴피 안착 검증과 구간 `Mutex` 잠금·해제를 결합해 정면 대치 데드락을 원천 차단하는 트래픽 오케스트레이션 아키텍처

---

## 다이어그램
```mermaid
%%{init: {"flowchart": {"wrappingWidth": 500, "padding": 20}}}%%
flowchart TB
    subgraph Process["MiniROP.exe"]
        direction TB

        subgraph SlotB["Slot B: RopServer (RopMqtt)"]
            direction TB
            Arbiter["[단일 차선 경합 & 우선순위 중재기]<br/>ZONE_CORR_5F 양방향 진입 경합 감지<br/>VIP 적재(P:100) vs 공차 복귀(P:20) 비교 후 POCKET_1 퇴피 지시"]
            Mutex["[협로 구간 Mutex & 복귀 시퀀서]<br/>lastNodeId == POCKET_1 안착 검증 후 구간 독점 잠금<br/>고순위 로봇 진출(N4) 확인 즉시 잠금 해제 및 본선 복귀(updateId:3)"]

            Arbiter -->|"포켓 대피 안착 확인"| Mutex
        end

        subgraph Broker["MqttBroker (TCP :21883)"]
            M_Node["내장 MQTT 이벤트 버스<br/>vda5050/v2/agv/+/order 및 state 양방향 중계"]
        end

        subgraph BottomSlots["현장 다중 로봇 계층 (5F 단일 차선 협로)"]
            direction LR
            Amr2["Slot D: AmrAgent (AMR-02 · P:20)<br/>공차 복귀 로봇 (동측 입구 CORR_E)<br/>updateId:2 POCKET_1 양보 대기 → updateId:3 본선 복귀"]
            Amr1["Slot D: AmrAgent (AMR-01 · P:100)<br/>VIP 화물 적재 로봇 (서측 입구 CORR_W)<br/>Mutex 독점 획득 후 CORR_W → CORR_E → N4 통과"]
        end

        %% 상하 순서 강제 고정
        SlotB ~~~ Broker
        Broker ~~~ BottomSlots

        SlotB ==>|"1. 저순위 포켓 대피 하달<br/>(updateId: 2, CORR_E→POCKET_1)"| Broker
        Broker ==>|"2. 대피 이동 및 안착 보고<br/>(lastNode: POCKET_1)"| Amr2
        SlotB ==>|"3. 협로 Mutex 잠금 & 단독 통과<br/>(updateId: 2, CORR_W→CORR_E→N4)"| Broker
        Broker ==>|"4. VIP 협로 통과 완료 보고<br/>(lastNode: N4) → AMR-02 복귀"| Amr1
    end

    style Arbiter fill:#5b21b6,stroke:#a78bfa,stroke-width:2px,color:#ffffff
    style Mutex fill:#1e293b,stroke:#64748b,stroke-width:1px,color:#cbd5e1
```