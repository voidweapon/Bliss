import importlib.util
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest import mock


SCRIPT = Path(__file__).resolve().parent / "run.py"
SPEC = importlib.util.spec_from_file_location("sprint1_real_login", SCRIPT)
runner = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runner)


class Sprint1RealLoginTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.output = Path(self.directory.name)

    def test_server_ready_precedes_unity(self):
        server = mock.Mock()
        server.poll.return_value = None
        server.stdout = iter(["Server Init Success\n"])
        server.pid = 1234
        build = subprocess.CompletedProcess([], 0)
        with mock.patch.object(runner, "start_server", return_value=server), \
                mock.patch.object(runner.subprocess, "run", return_value=build), \
                mock.patch.object(runner, "wait_for_server_ready", return_value=True) as ready, \
                mock.patch.object(runner, "run_unity_test", return_value=0) as unity:
            result = runner.run_sprint1(Path("/Unity"), self.output)

        self.assertEqual(0, result)
        ready.assert_called_once_with(server)
        unity.assert_has_calls([
            mock.call(Path("/Unity"), self.output, "RealServerInjectionTests.NoInjectionKeepsProductionHandlers", server),
            mock.call(Path("/Unity"), self.output, "RealServerInjectionTests.InjectionRegistersProbeAndPreservesProductionHandlers", server),
            mock.call(Path("/Unity"), self.output, "RealServerInjectionTests.InjectionIsConsumedOnceAndCleared", server),
            mock.call(Path("/Unity"), self.output, "RealServerInjectionTests.ObservationRejectsMissingDuplicateOrWrongScene", server),
            mock.call(Path("/Unity"), self.output, "RealServerLoginTests.RealServerLoginSucceeds", server),
        ])

    def test_server_failure_stops_before_unity(self):
        server = mock.Mock()
        server.pid = 1234
        build = subprocess.CompletedProcess([], 0)
        with mock.patch.object(runner, "start_server", return_value=server), \
                mock.patch.object(runner.subprocess, "run", return_value=build), \
                mock.patch.object(runner, "wait_for_server_ready", return_value=False), \
                mock.patch.object(runner, "run_unity_test") as unity:
            result = runner.run_sprint1(Path("/Unity"), self.output)

        self.assertNotEqual(0, result)
        unity.assert_not_called()

    def test_only_owned_server_is_terminated(self):
        owned = mock.Mock()
        owned.pid = 4321
        owned.poll.return_value = None
        foreign = mock.Mock()
        foreign.pid = 9876

        runner.cleanup_server(owned)

        owned.terminate.assert_called_once_with()
        owned.wait.assert_called_once()
        foreign.terminate.assert_not_called()


if __name__ == "__main__":
    unittest.main()
