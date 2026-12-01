using UnityEngine;
using UnityEngine.Networking;
using System.Collections;

// 11강 실습 12: 광고를 몇 번 보여 줬는지 세어 Firebase adstats/{uid}/{종류} 에 올린다
// 강의노트의 AuthManager 대신, 이 게임은 로그인 정보가 DeliveryGame 안에 있다 (DeliveryGame.Uid, DeliveryGame.IdToken)
public class AdStats : MonoBehaviour
{
    public string dbUrl = DeliveryGame.FirebaseUrl;   // Realtime Database 주소. 끝에 / 없이 (ScoreSaver 와 같은 주소)
    public static AdStats Instance;

    void Awake() { Instance = this; }

    public void Count(string kind)                     // "interstitial" 또는 "rewarded"
    {
        int n = PlayerPrefs.GetInt("ad_" + kind, 0) + 1; // 기기에 누적
        PlayerPrefs.SetInt("ad_" + kind, n); PlayerPrefs.Save();
        if (DeliveryGame.Uid != "") StartCoroutine(Put(kind, n));
    }

    IEnumerator Put(string kind, int n)
    {
        string url = dbUrl + "/adstats/" + DeliveryGame.Uid + "/" + kind + ".json?auth=" + DeliveryGame.IdToken;
        UnityWebRequest req = UnityWebRequest.Put(url, n.ToString());         // 본문은 숫자 하나
        req.SetRequestHeader("Content-Type", "application/json");
        yield return req.SendWebRequest();
        Debug.Log(req.result == UnityWebRequest.Result.Success ? "adstats " + kind + " = " + n : "adstats failed " + req.error);
        req.Dispose();
    }
}
