using System;
using System.Threading.Tasks;

namespace CS2MCP
{
    public static class RequestGateTests
    {
        public static int Run()
        {
            int checks = 0;
            Action<bool, string> check = (condition, message) =>
            {
                if (!condition) throw new Exception(message);
                checks++;
            };
            var gate = new RequestGate();
            check(gate.TryAbandon(), "a queued request can be abandoned");
            check(!gate.TryBegin(), "an abandoned request never runs");
            gate = new RequestGate();
            check(gate.TryBegin(), "a queued request can start");
            check(!gate.TryAbandon(), "a started request cannot be reported as cancelled");
            check(!gate.TryBegin(), "a request starts only once");
            for (int i = 0; i < 2000; i++)
            {
                var raced = new RequestGate();
                bool began = false;
                bool abandoned = false;
                Parallel.Invoke(() => began = raced.TryBegin(), () => abandoned = raced.TryAbandon());
                if (began == abandoned) throw new Exception("exactly one side must win the race");
            }
            checks++;
            return checks;
        }
    }
}
