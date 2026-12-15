using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Networking;
using System;
using System.Collections;
using System.Collections.Generic;

// DummyIAP — 수업용 결제 모듈 (실제 결제 아님)
// 결제 창, 결제 처리, 코인 지급과 서버 저장, 구매 기록, 보유 상품 복원을 이 파일이 맡음.
// 게임 쪽에서는 아래 일곱 가지만 부르면 됨.
//
//   DummyIAP.Init(uid, idToken, OnReady);        서버에서 코인과 보유 상품을 읽어 온 뒤 OnReady() 를 부름
//   DummyIAP.GetProduct("coin_100")              상품 정보 (title, price)
//   DummyIAP.Buy("coin_100", OnResult);          결제 창을 띄우고, 끝나면 OnResult(PurchaseResult) 를 부름
//   DummyIAP.Coins                               서버에 저장된 코인
//   DummyIAP.Spend(30, OnSpent);                 서버에서 코인을 깎은 뒤 OnSpent(bool 성공) 를 부름
//   DummyIAP.IsOwned("no_ads")                   한 번만 사는 상품을 샀는가
//   DummyIAP.OnChanged = Refresh;                코인이나 보유 상품이 바뀌면 Refresh() 를 부름
//
// 설치: 첫 화면 다음 씬 (Menu) 에 빈 오브젝트를 만들고 이 스크립트를 붙인 뒤 Db Url 입력. 씬이 바뀌어도 유지됨.
// 서버: 같은 폴더의 firebase_rules.txt 를 Firebase 규칙에 추가해야 저장됨.
// [택배기사 수정] labelFont: 웹 빌드에서 결제 창 한글이 깨지지 않도록 게임 글꼴을 받아 씀 (OnGUI 세 줄)

public enum ProductType { Consumable, NonConsumable }                  // 소모성 (여러 번 구매) / 한 번만 사는 상품
public enum PurchaseState { Success, Cancelled, Failed, AlreadyOwned, Pending }
public enum TestMode { Normal, AlwaysFail, Pending }                   // 정상 / 항상 실패 / 대기했다가 나중에 완료

[Serializable]
public class DummyProduct
{
    public string id;                              // 상품 ID. 코드에서 이 이름으로 부름
    public string title;                           // 화면과 결제 창에 보이는 이름
    public string price;                           // 표시용 가격
    public ProductType type;
    public int coins;                              // 결제가 끝나면 지급할 코인. 없으면 0
}

public class PurchaseResult
{
    public PurchaseState state;
    public string productId;
    public string transactionId = "";              // 거래 번호. 결제가 승인됐을 때만
    public string message = "";                    // 화면에 보여 줄 이유: 취소, 결제 실패, 이미 보유, 결제 대기 ...
}

public class DummyIAP : MonoBehaviour
{
    [Header("서버")]
    public string dbUrl;                           // Realtime Database 주소
    [Header("상품 (스토어에 등록한 상품 목록의 역할)")]
    public DummyProduct[] products = {
        new DummyProduct { id = "coin_100", title = "코인 100개", price = "1,200원", type = ProductType.Consumable, coins = 100 },
        new DummyProduct { id = "no_ads", title = "광고 제거", price = "3,300원", type = ProductType.NonConsumable, coins = 0 },
    };
    [Header("테스트")]
    public TestMode testMode = TestMode.Normal;
    public float processSeconds = 1.5f;            // 결제를 처리하는 시간
    public float pendingSeconds = 5f;              // Pending 일 때, 결과를 돌려준 뒤 결제가 완료되기까지의 시간

    public static Font labelFont;                  // [택배기사 수정] 결제 창 글꼴 (없으면 기본 글꼴)

    // ---------- 게임 쪽에서 쓰는 것
    public static int Coins { get; private set; }
    public static bool IsReady { get; private set; }
    public static Action OnChanged;

    public static void Init(string uid, string idToken, Action onReady)
    {
        if (!Check()) return;
        IsReady = false; userId = uid; token = idToken;
        instance.StartCoroutine(instance.Load(onReady));
    }

    public static DummyProduct GetProduct(string id)
    {
        if (!Check()) return null;
        foreach (DummyProduct p in instance.products) if (p.id == id) return p;
        return null;
    }

    public static bool IsOwned(string id) { return owned.Contains(id); }

    public static void Buy(string id, Action<PurchaseResult> onResult)
    {
        if (!Check()) return;
        instance.StartBuy(id, onResult);
    }

    public static void Spend(int amount, Action<bool> onDone)
    {
        if (!Check() || !IsReady || amount <= 0 || Coins < amount) { onDone(false); return; }
        instance.StartCoroutine(instance.SpendRoutine(amount, onDone));
    }

    // [택배기사 수정] 보상형 광고로 코인을 받을 때 (서버에 저장된 뒤에만 Coins가 바뀜)
    public static void Earn(int amount, Action<bool> onDone)
    {
        if (!Check() || !IsReady || amount <= 0) { onDone(false); return; }
        instance.StartCoroutine(instance.SpendRoutine(-amount, onDone));
    }

    // ---------- 내부
    class Flag { public bool ok; }
    enum Screen_ { None, Confirm, Processing, Result }

    static DummyIAP instance;
    static string userId = "", token = "";
    static HashSet<string> owned = new HashSet<string>();

    Screen_ screen = Screen_.None;
    DummyProduct current;
    PurchaseResult result;
    Action<PurchaseResult> callback;
    float prevScale = 1f;
    EventSystem eventSystem;

    void Awake()
    {
        if (instance != null && instance != this) { Destroy(gameObject); return; }      // 씬에 다시 들어와도 하나만 유지
        instance = this; DontDestroyOnLoad(gameObject);
    }

    static bool Check()
    {
        if (instance != null) return true;
        Debug.LogError("DummyIAP: 씬에 DummyIAP 오브젝트가 없음. Menu 씬에 빈 오브젝트를 만들어 붙이고 Login 씬에서 재생");
        return false;
    }

    static void Changed()
    {
        if (OnChanged == null) return;
        try { OnChanged(); }
        catch (Exception e) { Debug.LogWarning("DummyIAP: OnChanged 처리 중 오류 (씬을 떠날 때 OnChanged = null 을 했는지 확인) " + e.Message); }
    }

    string Url(string path) { return dbUrl.TrimEnd('/') + "/" + path + ".json?auth=" + token; }

    // 서버에서 코인과 보유 상품을 읽어 옴 (구매 복원). 실패하면 onReady 를 부르지 않음
    IEnumerator Load(Action onReady)
    {
        Coins = 0; owned.Clear();
        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(token))
        {
            Debug.LogError("DummyIAP: 초기화 실패. 로그인 정보가 없음 → Login 씬에서 재생해 로그인한 뒤 들어왔는지 확인");
            yield break;
        }
        if (string.IsNullOrEmpty(dbUrl))
        {
            Debug.LogError("DummyIAP: 초기화 실패. DummyIAP 오브젝트의 Db Url 이 비어 있음");
            yield break;
        }
        using (UnityWebRequest req = UnityWebRequest.Get(Url("wallets/" + userId + "/coins")))
        {
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success) { LoadFailed("wallets", req); yield break; }
            int value;
            if (int.TryParse(req.downloadHandler.text, out value)) Coins = value;         // 저장된 적이 없으면 null 이 오고 0 으로 둠
        }
        using (UnityWebRequest req = UnityWebRequest.Get(Url("purchases/" + userId)))
        {
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success) { LoadFailed("purchases", req); yield break; }
            string text = req.downloadHandler.text;
            foreach (DummyProduct p in products)
                if (p.type == ProductType.NonConsumable && text.Contains("\"product\":\"" + p.id + "\"")) owned.Add(p.id);
        }
        IsReady = true;
        Debug.Log("DummyIAP: 준비 완료. 코인 " + Coins + ", 보유 상품 " + owned.Count + "개");
        if (onReady != null) onReady();
    }

    void LoadFailed(string path, UnityWebRequest req)
    {
        string why = req.responseCode == 401
            ? "서버가 거절함 (401). ① Firebase 규칙에 " + path + " 블록을 붙여 넣고 게시했는지 ② 로그인한 지 1시간이 지났으면 로그아웃 후 다시 로그인"
            : "서버에 닿지 못함. Db Url 이 맞는지 확인 (" + req.error + ")";
        Debug.LogError("DummyIAP: 초기화 실패. " + why);
    }

    void StartBuy(string id, Action<PurchaseResult> onResult)
    {
        if (screen != Screen_.None) return;                        // 결제 창이 이미 떠 있으면 무시
        current = GetProduct(id); callback = onResult;
        result = new PurchaseResult { productId = id, state = PurchaseState.Failed };
        if (!IsReady) { result.message = "초기화 전"; Close(); return; }
        if (current == null) { result.message = "없는 상품"; Close(); return; }
        if (current.type == ProductType.NonConsumable && IsOwned(id)) { result.state = PurchaseState.AlreadyOwned; result.message = "이미 보유"; Close(); return; }
        Pause(true); screen = Screen_.Confirm;                     // 결제 창을 띄움
    }

    IEnumerator Process()
    {
        screen = Screen_.Processing;
        yield return new WaitForSecondsRealtime(processSeconds);   // 결제 서버의 승인을 기다리는 시간
        if (testMode == TestMode.AlwaysFail) { result.state = PurchaseState.Failed; result.message = "결제 실패"; }
        else
        {
            result.transactionId = "T" + DateTime.Now.Ticks;       // 거래 번호 발급
            if (testMode == TestMode.Pending)
            {
                result.state = PurchaseState.Pending; result.message = "결제 대기";
                StartCoroutine(CompleteLater(current, result.transactionId));
            }
            else
            {
                Flag flag = new Flag();
                yield return Fulfill(current, result.transactionId, flag);
                if (flag.ok) result.state = PurchaseState.Success;
                else { result.state = PurchaseState.Failed; result.message = "서버 기록 실패"; }
            }
        }
        screen = Screen_.Result;                                   // 결과 화면. 확인을 누르면 Close
    }

    // 대기 결제: 결과를 돌려준 뒤 나중에 완료됨
    IEnumerator CompleteLater(DummyProduct product, string transactionId)
    {
        yield return new WaitForSecondsRealtime(pendingSeconds);
        Flag flag = new Flag();
        yield return Fulfill(product, transactionId, flag);
        Debug.Log("DummyIAP: 대기하던 결제 " + product.id + (flag.ok ? " 완료" : " 실패"));
    }

    // 구매를 서버에 기록하고 지급. 기록이 먼저, 지급이 나중
    IEnumerator Fulfill(DummyProduct product, string transactionId, Flag flag)
    {
        string body = "{\"product\":\"" + product.id + "\",\"time\":{\".sv\":\"timestamp\"}}";
        using (UnityWebRequest req = UnityWebRequest.Put(Url("purchases/" + userId + "/" + transactionId), body))
        {
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success)
            {
                Debug.LogError("DummyIAP: 구매 기록 실패 (규칙에 purchases 가 있는지 확인) " + req.error);
                flag.ok = false; yield break;
            }
        }
        if (product.type == ProductType.NonConsumable) owned.Add(product.id);
        flag.ok = true;
        if (product.coins > 0) yield return SaveCoins(Coins + product.coins, flag);
        Changed();
    }

    IEnumerator SaveCoins(int value, Flag flag)
    {
        using (UnityWebRequest req = UnityWebRequest.Put(Url("wallets/" + userId + "/coins"), value.ToString()))
        {
            yield return req.SendWebRequest();
            flag.ok = req.result == UnityWebRequest.Result.Success;
            if (flag.ok) Coins = value;
            else Debug.LogError("DummyIAP: 코인 저장 실패 (규칙에 wallets 가 있는지 확인) " + req.error);
        }
    }

    IEnumerator SpendRoutine(int amount, Action<bool> onDone)
    {
        Flag flag = new Flag();
        yield return SaveCoins(Coins - amount, flag);
        if (flag.ok) Changed();
        onDone(flag.ok);
    }

    void Close()
    {
        if (screen != Screen_.None) Pause(false);
        screen = Screen_.None;
        Action<PurchaseResult> cb = callback; callback = null;
        Debug.Log("DummyIAP: 구매 " + result.productId + " → " + result.state + " " + result.transactionId + " " + result.message);
        if (cb != null) cb(result);                                // 게임 쪽 함수를 부름
    }

    void Pause(bool on)
    {
        if (on) { prevScale = Time.timeScale; Time.timeScale = 0f; eventSystem = EventSystem.current; }
        else Time.timeScale = prevScale;
        if (eventSystem != null) eventSystem.enabled = !on;        // 결제 창 뒤의 게임 버튼이 눌리지 않게
    }

    // ---------- 결제 창 (코드로 직접 그림)
    void OnGUI()
    {
        if (screen == Screen_.None) return;
        GUI.depth = -1000;
        int unit = Mathf.Max(Screen.height / 22, 14);
        GUI.color = new Color(0f, 0f, 0f, 0.6f);
        GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
        float w = Mathf.Min(Screen.width * 0.86f, unit * 17f), h = unit * 10f;
        Rect card = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
        GUI.color = Color.white;
        GUI.DrawTexture(card, Texture2D.whiteTexture);

        GUIStyle small = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(unit * 0.6f), alignment = TextAnchor.MiddleCenter, wordWrap = false };
        small.normal.textColor = new Color(0.42f, 0.48f, 0.55f);
        GUIStyle big = new GUIStyle(GUI.skin.label) { fontSize = unit, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        big.normal.textColor = new Color(0.1f, 0.16f, 0.24f);
        GUIStyle button = new GUIStyle(GUI.skin.button) { fontSize = Mathf.RoundToInt(unit * 0.8f) };
        if (labelFont != null) { small.font = labelFont; big.font = labelFont; button.font = labelFont; }   // [택배기사 수정]

        GUI.Label(new Rect(card.x, card.y + unit * 0.6f, w, unit * 1.2f), "테스트 결제 (실제 결제 아님)", small);
        GUI.Label(new Rect(card.x, card.y + unit * 2.2f, w, unit * 1.6f), current.title, big);
        Rect line = new Rect(card.x, card.y + unit * 4.0f, w, unit * 1.6f);
        Rect left = new Rect(card.x + unit, card.yMax - unit * 3f, w / 2f - unit * 1.5f, unit * 2f);
        Rect right = new Rect(card.x + w / 2f + unit * 0.5f, card.yMax - unit * 3f, w / 2f - unit * 1.5f, unit * 2f);
        Rect center = new Rect(card.x + w / 4f, card.yMax - unit * 3f, w / 2f, unit * 2f);

        if (screen == Screen_.Confirm)
        {
            GUI.Label(line, current.price, big);
            if (GUI.Button(left, "취소", button)) { result.state = PurchaseState.Cancelled; result.message = "취소"; Close(); }
            if (GUI.Button(right, "결제하기", button)) StartCoroutine(Process());
        }
        else if (screen == Screen_.Processing) GUI.Label(line, "결제 처리 중...", small);
        else
        {
            string text = result.state == PurchaseState.Success ? "결제 완료" : result.state == PurchaseState.Pending ? "결제 대기 중" : "결제 실패";
            GUI.Label(line, text, big);
            if (GUI.Button(center, "확인", button)) Close();
        }
    }
}
