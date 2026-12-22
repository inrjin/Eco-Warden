using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// 컨트롤 패널의 상태 표시(현재 카메라 번호, 낮/밤)를 갱신한다.
/// 버튼 onClick 에 끼어들지 않고 값을 읽기만 해서, 기존 연결을 건드리지 않는다.
///
/// 폰트가 LiberationSans SDF 하나뿐이라 한글 글리프가 없다 → 표시는 전부 영문.
/// </summary>
public class ControlPanelStatus : MonoBehaviour
{
    [Header("상태를 읽어올 대상")]
    public CameraSwitcher cameraSwitcher;
    public DayNightToggle dayNightToggle;

    [Header("갱신할 UI")]
    public TMP_Text cameraStatusText;
    public TMP_Text dayNightStatusText;
    public Image dayNightIcon;        // 낮/밤에 따라 색이 바뀌는 칩

    [Header("낮/밤 아이콘 색")]
    public Color dayColor = new Color(1f, 0.76f, 0.29f);      // 앰버
    public Color nightColor = new Color(0.31f, 0.45f, 0.85f);  // 인디고

    // 값이 바뀔 때만 갱신한다 — 매 프레임 TMP 를 다시 만들면 낭비다
    private int lastIndex = -1;
    private int lastCount = -1;
    private int lastIsDay = -1;

    void Update()
    {
        if (cameraSwitcher != null && cameraStatusText != null)
        {
            int idx = cameraSwitcher.CurrentIndex;
            int cnt = cameraSwitcher.CameraCount;
            if (idx != lastIndex || cnt != lastCount)
            {
                lastIndex = idx;
                lastCount = cnt;
                cameraStatusText.text = (cnt > 0) ? $"{idx + 1}/{cnt}" : "-";
            }
        }

        if (dayNightToggle != null)
        {
            int isDay = dayNightToggle.IsDay ? 1 : 0;
            if (isDay != lastIsDay)
            {
                lastIsDay = isDay;
                if (dayNightStatusText != null)
                {
                    dayNightStatusText.text = (isDay == 1) ? "DAY" : "NIGHT";
                }
                if (dayNightIcon != null)
                {
                    dayNightIcon.color = (isDay == 1) ? dayColor : nightColor;
                }
            }
        }
    }
}
