using MoonSharp.Interpreter;
using UnityEngine;

public class ContentRunner : MonoBehaviour
{
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        
    }

    // Update is called once per frame
    void Update()
    {
        
    }
    //limited to paper on the stand
    string GetLuaString(string scriptString)
    {
        DynValue res = Script.RunString(scriptString);
        return res.String;
    }
}
