'use client';

import { useState } from 'react';

import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Edit2, Plus, Trash2, Play } from 'lucide-react';
import { toast } from 'sonner';

import {
  Button,
  Card,
  CardContent,
  CardHeader,
  CardTitle,
  Input,
  Textarea,
  ScrollArea,
  Badge,
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
  DialogFooter,
} from '@/components/ui';
import { playgroundScenariosApi } from '@/lib/api/playground-scenarios.api';
import type {
  PlaygroundTestScenarioDto,
  CreatePlaygroundTestScenario,
  UpdatePlaygroundTestScenario,
} from '@/lib/api/schemas/playground-scenarios.schemas';

import { scenarioFailure } from './playground-errors';
import {
  emptyScenarioForm,
  formProblem,
  formToCreate,
  formToUpdate,
  runMessages,
  scenarioToForm,
  type ScenarioFormData,
} from './scenario-form';

interface ScenarioManagerProps {
  agentDefinitionId: string;
  onRunScenario: (scenario: PlaygroundTestScenarioDto) => void;
}

export function ScenarioManager({ agentDefinitionId, onRunScenario }: ScenarioManagerProps) {
  const queryClient = useQueryClient();
  const [isDialogOpen, setIsDialogOpen] = useState(false);
  const [editing, setEditing] = useState<PlaygroundTestScenarioDto | null>(null);
  const [form, setForm] = useState<ScenarioFormData>(emptyScenarioForm);

  const {
    data: scenarios = [],
    isLoading,
    isError,
    error: loadError,
  } = useQuery({
    queryKey: ['playground-scenarios', agentDefinitionId],
    queryFn: () => playgroundScenariosApi.getAll({ agentDefinitionId }),
    enabled: !!agentDefinitionId,
  });

  const createMutation = useMutation({
    mutationFn: (data: CreatePlaygroundTestScenario) => playgroundScenariosApi.create(data),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['playground-scenarios'] });
      toast.success('Scenario created');
      closeDialog();
    },
    onError: error => toast.error(scenarioFailure(error, 'Failed to create scenario')),
  });

  const updateMutation = useMutation({
    mutationFn: ({ id, data }: { id: string; data: UpdatePlaygroundTestScenario }) =>
      playgroundScenariosApi.update(id, data),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['playground-scenarios'] });
      toast.success('Scenario updated');
      closeDialog();
    },
    onError: error => toast.error(scenarioFailure(error, 'Failed to update scenario')),
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => playgroundScenariosApi.delete(id),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['playground-scenarios'] });
      toast.success('Scenario deleted');
    },
    onError: error => toast.error(scenarioFailure(error, 'Failed to delete scenario')),
  });

  const closeDialog = () => {
    setIsDialogOpen(false);
    setEditing(null);
    setForm(emptyScenarioForm);
  };

  const openCreate = () => {
    setEditing(null);
    setForm(emptyScenarioForm);
    setIsDialogOpen(true);
  };

  const openEdit = (scenario: PlaygroundTestScenarioDto) => {
    setEditing(scenario);
    setForm(scenarioToForm(scenario));
    setIsDialogOpen(true);
  };

  const handleSave = () => {
    const problem = formProblem(form, editing?.messages);
    if (problem) {
      toast.error(problem);
      return;
    }

    if (editing) {
      updateMutation.mutate({ id: editing.id, data: formToUpdate(form, editing) });
    } else {
      createMutation.mutate(formToCreate(form, agentDefinitionId));
    }
  };

  const isSaving = createMutation.isPending || updateMutation.isPending;

  if (!agentDefinitionId) {
    return (
      <div className="text-sm text-muted-foreground text-center py-8">
        Select an agent to manage test scenarios
      </div>
    );
  }

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between">
        <h3 className="text-lg font-semibold">Test Scenarios</h3>
        <Button size="sm" onClick={openCreate}>
          <Plus className="h-4 w-4 mr-1" />
          New
        </Button>
      </div>

      {isLoading && (
        <div className="text-sm text-muted-foreground text-center py-4">Loading scenarios...</div>
      )}

      {/* #5387: a list that failed is not an empty list: saying "No scenarios yet" hid every scenario. */}
      {isError && (
        <div role="alert" className="text-sm text-destructive-text text-center py-8">
          {scenarioFailure(loadError, 'Could not load the scenarios')}
        </div>
      )}

      {!isLoading && !isError && scenarios.length === 0 && (
        <div className="text-sm text-muted-foreground text-center py-8">
          No scenarios yet. Create one to get started.
        </div>
      )}

      <ScrollArea className="max-h-[500px]">
        <div className="space-y-3">
          {scenarios.map(scenario => (
            <Card key={scenario.id}>
              <CardHeader className="pb-2">
                <div className="flex items-center justify-between">
                  <CardTitle className="text-sm">{scenario.name}</CardTitle>
                  <div className="flex gap-1">
                    <Button
                      variant="ghost"
                      size="icon"
                      className="h-7 w-7"
                      onClick={() => onRunScenario(scenario)}
                      title="Run scenario"
                    >
                      <Play className="h-3.5 w-3.5" />
                    </Button>
                    <Button
                      variant="ghost"
                      size="icon"
                      className="h-7 w-7"
                      onClick={() => openEdit(scenario)}
                      title="Edit scenario"
                    >
                      <Edit2 className="h-3.5 w-3.5" />
                    </Button>
                    <Button
                      variant="ghost"
                      size="icon"
                      className="h-7 w-7 text-destructive-text"
                      onClick={() => deleteMutation.mutate(scenario.id)}
                      title="Delete scenario"
                    >
                      <Trash2 className="h-3.5 w-3.5" />
                    </Button>
                  </div>
                </div>
              </CardHeader>
              <CardContent className="pt-0">
                <p className="text-xs text-muted-foreground mb-2">{scenario.description}</p>
                <div className="text-xs bg-muted rounded p-2 mb-2 line-clamp-2">
                  {runMessages(scenario).userMessage}
                </div>
                {scenario.tags.length > 0 && (
                  <div className="flex flex-wrap gap-1">
                    {scenario.tags.map(tag => (
                      <Badge key={tag} variant="outline" className="text-xs py-0 px-1.5">
                        {tag}
                      </Badge>
                    ))}
                  </div>
                )}
              </CardContent>
            </Card>
          ))}
        </div>
      </ScrollArea>

      {/* Create/Edit Dialog */}
      <Dialog open={isDialogOpen} onOpenChange={open => !open && closeDialog()}>
        <DialogContent className="max-w-lg">
          <DialogHeader>
            <DialogTitle>{editing ? 'Edit Scenario' : 'New Scenario'}</DialogTitle>
          </DialogHeader>

          <div className="space-y-4">
            <div>
              <label className="text-sm font-medium mb-1 block">Name *</label>
              <Input
                value={form.name}
                onChange={e => setForm(f => ({ ...f, name: e.target.value }))}
                placeholder="e.g. Catan setup rules"
              />
            </div>

            <div>
              <label className="text-sm font-medium mb-1 block">Description *</label>
              <Input
                value={form.description}
                onChange={e => setForm(f => ({ ...f, description: e.target.value }))}
                placeholder="Brief description of what this tests"
              />
            </div>

            <div>
              <label className="text-sm font-medium mb-1 block">User Message *</label>
              <Textarea
                value={form.userMessage}
                onChange={e => setForm(f => ({ ...f, userMessage: e.target.value }))}
                placeholder="The message to send to the agent"
                rows={3}
              />
            </div>

            <div>
              <label className="text-sm font-medium mb-1 block">System Message Override</label>
              <Textarea
                value={form.systemMessage}
                onChange={e => setForm(f => ({ ...f, systemMessage: e.target.value }))}
                placeholder="Optional system message override"
                rows={2}
              />
            </div>

            <div>
              <label className="text-sm font-medium mb-1 block">Expected Outcome</label>
              <Textarea
                value={form.expectedOutcome}
                onChange={e => setForm(f => ({ ...f, expectedOutcome: e.target.value }))}
                placeholder="What a good answer contains"
                rows={2}
              />
            </div>

            <div>
              <label className="text-sm font-medium mb-1 block">Tags</label>
              <Input
                value={form.tags}
                onChange={e => setForm(f => ({ ...f, tags: e.target.value }))}
                placeholder="Comma-separated: rules, beginner, catan"
              />
            </div>
          </div>

          <DialogFooter>
            <Button variant="outline" onClick={closeDialog}>
              Cancel
            </Button>
            <Button onClick={handleSave} disabled={isSaving}>
              {isSaving ? 'Saving...' : editing ? 'Update' : 'Create'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}
