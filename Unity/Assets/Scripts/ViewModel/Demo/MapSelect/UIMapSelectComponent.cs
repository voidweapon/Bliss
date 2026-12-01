using ET;
using UnityEngine.UI;

namespace Bliss
{
    public class UIMapSelectComponent : Entity, IAwake, IDestroy
    {
        public Button Btn_Enter;
        /// <summary>The cancellation token for the active Map enter operation.</summary>
        public ETCancellationToken EnterMapCancellation;
    }
}