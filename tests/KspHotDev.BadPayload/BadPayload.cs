using System;
using KspHotDev;

namespace KspHotDev.BadPayload
{
    public sealed class BadPayload : IHotPayload
    {
        public void Initialize(HotPayloadContext context)
        {
            throw new InvalidOperationException("intentional rollback test");
        }

        public void Shutdown()
        {
        }

        public void OnUpdate()
        {
        }

        public void OnFixedUpdate()
        {
        }

        public void OnGui()
        {
        }
    }
}
