## 아키텍처 구조 (v1.0) 

```mermaid
flowchart LR
    A[Slot A: WMS Client] -->|HTTP POST| H[ChaosHttpHandler]
    H -->|localhost:5000| B[Slot B: Kestrel Server]
```

## 실행 및 패킷 트레이스 검증 결과
![Day 1 실행 결과](./images/day01_trace.png)