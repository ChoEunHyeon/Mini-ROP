# Ex009 "사각지대 AI CCTV의 추론 지연으로 5.2초 전의 과거 안전 판정(Stale Frame)이 뒤늦게 수신되었을 때"

> [!NOTE]
> 현장 상황: 복도에서 ㄱ자 사각지대 코너(`N3_BLIND_CORNER`)로 진입하려는 로봇(`AMR-01`)의 온보드 센서 시야 한계를 보완하기 위해 천장 지능형 CCTV(`CCTV-01`)와 연동함. RTSP 스트림 버퍼링 및 AI 분석 서버의 GPU 큐 적체로 인해 `5.2초`(`5200ms`) 전에 촬영된 과거의 `'보행자 없음(ZONE_CLEAR)'` 판정 패킷이 뒤늦게 도착하며, 그사이 실제 코너 내부에는 보행자가 이미 진입해 있는 상태임

---

## 1. 방어 OFF — 과거 비전 프레임 무검증 신뢰 및 고속(`1.2m/s`) 코너 진입으로 인한 급접근 사고
> [!CAUTION]
> 방어 OFF: 관제 서버(ROP)가 비전 패킷의 촬영 경과 시간을 검증하지 않고 뒤늦게 도착한 `'ZONE_CLEAR'` 값만 그대로 신뢰하여 코너 구간(`N2_CORNER_WAIT→N3_BLIND_CORNER`)에 일반 최고 속도(`1.2m/s`) 진입을 허가함. 고속으로 모퉁이를 돌던 로봇이 코너 너머 보행자를 뒤늦게 조우하면서 제동 거리가 시야 확보 거리를 초과해 비상 정지(`E-STOP`) 및 적재물 전도 위험 사고 발생

<p align="center">
  <img src="./images/09OFF.gif" width="820" alt="방어 OFF 시연" />
</p>

---

## 2. 방어 ON — 프레임 신선도(`TTL`) 검증 기반 과거 패킷 폐기 및 서행(`0.3m/s` Creep Mode) Fail-Safe 전환
> [!TIP]
> 방어 ON: 관제 서버가 코너 진입 전 대기점(`N2_CORNER_WAIT`)에서 수신된 CCTV 패킷의 촬영 경과 시간(`FrameAgeMs: 5200ms`)이 허용 유효기간(`TtlLimitMs: 1000ms`)을 초과했음을 감지하고 해당 `'ZONE_CLEAR'` 판정을 즉시 불신·폐기함. 외부 비전 인프라 지연 시 로봇을 무한 정지시켜 물류를 마비시키는 대신 VDA 5050 주행 속도 상한을 `0.3m/s` 서행(`Creep Mode`)으로 낮춰 진입(`updateId: 2`)시키며, 제동 거리가 짧아진 로봇은 온보드 LiDAR 근거리 감지만으로 코너 보행자를 충격 없이 회피·통과함

<p align="center">
  <img src="./images/09ON.gif" width="820" alt="방어 ON 시연" />
</p>

---
### 실제 현장과 다른 점: 실제 RTSP 영상 스트림과 GPU 추론 파이프라인 대신 `PublishDelayedVisionFrameAsync()`에 촬영 경과 시간(`5200ms`) 메타데이터를 주입해 지연 패킷을 재현했으며,<br/>`OnBeforeNodeArrivalAsync` 훅에서 로봇에 인가된 진입 속도(`CurrentMaxSpeedMps`: `1.2m/s` vs `0.3m/s`)에 따라 사각지대 제동 여유 거리 확보 여부를 판정함
---

### **요약:** 외부 AI 인프라의 추론 지연으로 인한 과거 데이터 오판 위험을 타임스탬프 신선도(`TTL`) 검증으로 차단하고, 인프라 불신 시 온보드 센서 기반의 저속 주행으로 안전과 운영 가용성을 함께 확보하는 Fail-Safe(우아한 성능 저하) 관제 아키텍처

---

## 다이어그램
```mermaid
%%{init: {"flowchart": {"wrappingWidth": 500, "padding": 20}}}%%
flowchart TB
    subgraph Process["MiniROP.exe"]
        direction TB

        subgraph SlotB["Slot B: RopServer (RopMqtt)"]
            direction TB
            Guard["[비전 프레임 신선도(TTL) 검증기]<br/>CCTV 판정 수신 시 촬영 경과 시간 대조<br/>FrameAge(5200ms) > TTL(1000ms) 시 Stale 폐기"]
            Degrade["[Fail-Safe 속도 프로파일 제어기]<br/>인프라 비전 불신 시 주행 마비 대신<br/>MaxSpeedMps: 0.3m/s 서행(Creep) 오더 하달"]

            Guard -->|"TTL 만료 감지 (인프라 불신)"| Degrade
        end

        subgraph Broker["MqttBroker (TCP :21883)"]
            M_Node["내장 MQTT 이벤트 버스<br/>vda5050/v2/agv/+ 및 facility/v1/cctv/+ 중계"]
        end

        subgraph BottomSlots["현장 인프라 & 로봇 계층"]
            direction LR
            SlotC["Slot C: CctvAgent (CCTV-01)<br/>사각지대 AI 비전 노드<br/>GPU 큐 적체로 5.2초 전 ZONE_CLEAR 지연 발행"]
            SlotD["Slot D: AmrAgent (AMR-01)<br/>1차: N1_HALL → N2_CORNER_WAIT 접근<br/>2차: 0.3m/s 서행 전환 및 온보드 LiDAR 안전 통과"]
        end

        %% 상하 순서 강제 고정
        SlotB ~~~ Broker
        Broker ~~~ BottomSlots

        SlotC -.->|"1. 지연 비전 패킷 발행<br/>(ZONE_CLEAR, Age: 5200ms)"| Broker
        Broker -.->|"2. Stale 비전 이벤트 전달"| SlotB
        SlotB ==>|"3. TTL 초과 폐기 & 서행 연장<br/>(updateId:2, MaxSpeed: 0.3m/s)"| Broker
        Broker ==>|"4. 사각지대 코너 저속 진입<br/>(N2_CORNER_WAIT→<br/>N3_BLIND_CORNER)"| SlotD
    end

    style Guard fill:#5b21b6,stroke:#a78bfa,stroke-width:2px,color:#ffffff
    style Degrade fill:#1e293b,stroke:#64748b,stroke-width:1px,color:#cbd5e1
```