# Jelly Shader Demo

一個 Unity URP 的即時頂點果凍形變特效 Demo。
除了效果本身，這個專案更重要的目的是——**用兩份完整實作，並排對比把物理計算從 CPU 搬到 GPU 究竟改變了什麼。**

![Unity](https://img.shields.io/badge/Unity-6000.x-black?logo=unity)
![URP](https://img.shields.io/badge/Pipeline-URP-blue)
![HLSL](https://img.shields.io/badge/HLSL-Compute%20Shader-green)

---

## 核心物理概念

網格上的每個頂點都被視為一個獨立的彈簧質點。每幀有兩種力作用在它身上：

1. **回復力** — 按照頂點偏離靜止位置的距離，將它拉回原點
2. **壓力** — 來自外部接觸點的脈衝力，依距離平方衰減

這個物理模型天生適合平行化：頂點 `i` 在計算時只讀自己的位置與速度，完全不依賴鄰居的狀態。這讓它成為對比 CPU 與 GPU 兩種思路的絕佳範例。

---

## CPU 實作 — `Jellyfier.cs`

### 資料配置

```
CPU RAM（C# Managed Heap）
┌─────────────────────────────────┐
│  Vector3[] initialVertices  [n] │
│  Vector3[] currentVertices  [n] │
│  Vector3[] vertexVelocities [n] │
└─────────────────────────────────┘
```

所有狀態以 C# 陣列形式存在 CPU 的 Managed Heap 上。

### 每幀資料流

```
FixedUpdate()
│
├─ for i in 0..n                              ← O(n) 單執行緒序列迴圈
│   ├─ displacement = current[i] - initial[i]
│   ├─ velocity[i] -= bounceSpeed × Δt × displacement    （回復力）
│   ├─ velocity[i] *= 1 - stiffness × Δt                 （阻尼）
│   └─ current[i] += velocity[i] × Δt                    （積分位移）
│
├─ mesh.vertices = currentVertices    ← ⚠ 將 n 個頂點從 CPU RAM 上傳至 GPU VRAM
├─ mesh.RecalculateNormals()          ← O(n) CPU 重算法線
└─ mesh.RecalculateTangents()         ← O(n) CPU 重算切線
```

### 壓力事件（觸發式）

```
ApplyPressureToPoint(worldPos, pressure)
│
└─ for i in 0..n                              ← O(n) 序列迴圈
    ├─ dist = current[i] - localPos
    ├─ adaptedPressure = pressure / (1 + |dist|²)
    └─ velocity[i] += normalize(dist) × adaptedPressure × Δt
```

### 開銷分析

| 操作 | 複雜度 | 為什麼痛 |
|---|---|---|
| 彈簧積分迴圈 | O(n) | 單執行緒序列，大網格時 CPU 快取頻繁 miss |
| `mesh.vertices = arr` | O(n) 頻寬 | 每幀把完整頂點緩衝區透過匯流排重新上傳至 GPU VRAM |
| `RecalculateNormals` | O(n) | 每面做叉積，無法省略，否則光照錯誤 |
| `RecalculateTangents` | O(n) | 法線貼圖材質必要 |

**最關鍵的瓶頸是 `mesh.vertices` 上傳。**
CPU 把迴圈跑完之後，必須等 `n × 12 bytes` 搬過匯流排，GPU 才能開始渲染。這在 CPU 與 GPU 之間建立了一條每幀都要發生的強制串行等待鏈。以一個 10,000 頂點的網格、60 fps 來算，光這一步就有約 7 MB/s 的重複匯流排流量。

---

## GPU 實作 — `GPUJellyfier.cs` + Compute Shaders

### 資料配置

```
GPU VRAM（ComputeBuffer，每個 float3 佔 12 bytes）
┌──────────────────────────────────────┐
│  InitialPositionBuffer  [n × 12 B]  │  初始化時寫入一次，之後唯讀
│  PositionBuffer         [n × 12 B]  │  Compute Shader 讀寫；Vertex Shader 直接讀取
│  VelocityBuffer         [n × 12 B]  │  Compute Shader 讀寫
└──────────────────────────────────────┘

CPU RAM（每幀只傳純量/向量 uniform）
  float: Time, BounceSpeed, Stiffness, Pressure
  float3: Point（接觸點，已在 CPU 側轉換至 Local Space）
```

頂點位置在初始化之後**永遠不離開 VRAM**。

### 每幀資料流

```
FixedUpdate()（CPU 側：只設定 uniform、發出 Dispatch 指令）
│
├─ updateVelocityShader.SetBuffer × 3    ← 綁定 VRAM 緩衝區，O(1)
├─ updateVelocityShader.SetFloat × 3     ← 上傳純量 uniform，O(1)
└─ Dispatch( ceil(n / 64), 1, 1 )        ← 發出 GPU 工作
        │
        └─ GPU：ceil(n/64) 個 Thread Group，每組 64 條執行緒
               總計 n 條執行緒同時並行，各自負責一個頂點
               │
               ├─ displacement = Position[id] - InitialPosition[id]
               ├─ Velocity[id] -= BounceSpeed × Time × displacement
               ├─ Velocity[id] *= 1 - Stiffness × Time
               └─ Position[id] += Velocity[id] × Time
                                                        → 牆鐘時間 O(n/p)
                                                           p = GPU 活躍計算單元數
```

### 壓力事件（觸發式）

```
ApplyPressureToPoint(worldPos, pressure)
│
├─ localPos = InverseTransformPoint(worldPos)   ← 單次矩陣乘法，O(1)
├─ applyForceShader.SetBuffer × 2
├─ applyForceShader.SetFloats (Point, Pressure, Time)
└─ Dispatch( ceil(n / 64), 1, 1 )
        │
        └─ GPU：n 條執行緒並行
               dist = Position[id] - Point
               adaptedPressure = Pressure / (1 + |dist|)
               Velocity[id] += normalize(dist) × adaptedPressure × Time
```

### Vertex Shader 直接讀取 VRAM 緩衝區

Material 持有 `PositionBuffer` 的即時參照。Vertex Shader 用 `SV_VertexID` 當索引直接存取——**沒有 CPU 回讀、沒有 Staging Buffer、沒有任何資料複製**：

```hlsl
// JellyShader.shader — ForwardLit Vertex Stage
float3 posOS = IN.positionOS.xyz;
#if defined(HAS_BUFFER_ACCESS) && defined(_USE_COMPUTE_BUFFER)
posOS = _CurrentPosition[id];   // id = SV_VertexID，直接從 VRAM 讀
#endif
```

`_USE_COMPUTE_BUFFER` 這個 Shader Keyword 在執行期由 C# 端切換（`EnableKeyword` / `DisableKeyword`），同一份 Material 可以無縫降回標準 Mesh 路徑，不需要維護兩套 Material 資產。

### 開銷分析

| 操作 | 複雜度 | 說明 |
|---|---|---|
| `SetBuffer` + `SetFloat` 呼叫 | O(1) 常數 | Driver 開銷，微秒等級 |
| Dispatch（UpdateVelocity） | O(n/p) | 分攤到 p 個並行計算單元 |
| Dispatch（ApplyForce） | O(n/p) | 僅在輸入事件時觸發，非每幀 |
| 兩次 Dispatch 之間的同步 | 隱含屏障 | GPU 保證 UpdateVelocity 寫完後 VS 才讀 |
| Vertex Shader 讀取緩衝區 | O(1) per vertex | VRAM → 暫存器，無跨匯流排搬運 |

---

## 兩種做法對照

```
                CPU 版                             GPU 版
                ──────                             ──────
物理計算        for-loop，單執行緒                 ceil(n/64) Dispatch，p 執行緒並行
複雜度          O(n) 序列                          O(n/p) 並行
位置資料存放    Vector3[] 在 CPU Heap RAM           ComputeBuffer 在 GPU VRAM
每幀上傳量      mesh.vertices  (n × 12 B)          無，資料常駐 VRAM
法線重算        RecalculateNormals（O(n) CPU）      不執行（沿用 Mesh 原始法線）
每幀 CPU→GPU   PCIe/UMA 完整頂點緩衝區傳輸         僅純量 uniform（幾個 float）
渲染耦合        CPU 跑完 → 上傳 → GPU 才能渲染      VS 直接讀 VRAM，無串行等待
```

---

## 設計決策補充

**兩個 Compute Shader 而非一個。**
`UpdateVelocityCS` 每幀 `FixedUpdate` 都執行；`ApplyForceCS` 只在接觸事件觸發。拆開的原因是讓各自的 Kernel 保持最少的暫存器需求，同時避免在熱路徑 Kernel 裡引入條件分支。

**Thread Group 大小選 64。**
64 剛好能填滿一個 GPU Warp（NVIDIA 32 lanes）或 Wavefront（AMD 64 lanes）的倍數，同時讓 `ceil(n/64)` 的 Dispatch 開銷維持在最低。超出 `n` 的執行緒對 `RWStructuredBuffer` 的越界讀取在 HLSL 規範下回傳零，不會出錯。

**永遠不做 `GetData()` 回讀。**
CPU 在初始化之後從未對 `PositionBuffer` 呼叫 `GetData()`。位置資料對 CPU 是「只寫入一次」的黑盒。這是刻意的：任何回讀都會重新引入跨匯流排等待，把整個 GPU 路徑的設計意圖打掉。

**`_USE_COMPUTE_BUFFER` Keyword 作為零成本切換開關。**
Shader Variant 在 Build 期間編譯完成，執行期的 Keyword 分支在各自 Variant 裡完全消除，Vertex Shader 內不存在任何執行期 `if`。

---

## 專案結構

```
Assets/
├── Scripts/
│   ├── Jellyfier.cs               — CPU 實作
│   └── GPUJellyfier.cs            — GPU 實作
└── Shaders/
    ├── JellyShader.shader         — URP 表面著色器，透過 SV_VertexID 讀取 ComputeBuffer
    ├── UpdateVelocityCS.compute   — 彈簧積分 Kernel（64 threads/group）
    └── ApplyForceCS.compute       — 接觸壓力 Kernel（64 threads/group）
```

---

## 環境需求

- Unity 6000.x 以上
- Universal Render Pipeline
- Shader Model 3.5（D3D11 / D3D12 / Metal / Vulkan）
